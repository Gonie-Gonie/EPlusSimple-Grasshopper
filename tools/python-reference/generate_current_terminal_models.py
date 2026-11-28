"""Measure explicit terminal resources and converted assignments from current EPlusSimple GRMs."""
import argparse
import gzip
import hashlib
import inspect
import json
import os
from pathlib import Path
import subprocess
import sys
from types import SimpleNamespace


def generate(repository, upstream, output):
    from epsimple.core import hvac
    from epsimple.core.model import GreenRetrofitModel
    path="src/epsimple/core/hvac.py"; source=(upstream/path).resolve()
    inv=json.loads((repository/"upstream/main/public-symbol-inventory.json").read_bytes())
    lock=json.loads((repository/"upstream/main.lock.json").read_bytes())
    commit=subprocess.check_output(["git","-C",str(upstream),"rev-parse","HEAD"],text=True).strip()
    if (Path(hvac.__file__).resolve()!=source or commit!=inv["upstream_commit"] or commit!=lock["commit"] or
            "sha256:"+hashlib.sha256(source.read_bytes()).hexdigest()!=next(f["content_hash"] for f in inv["files"] if f["path"]==path)):
        raise ValueError("The HVAC module must match the locked checkout.")
    def digest(data):return "sha256:"+hashlib.sha256(data).hexdigest()
    def low(value):
        family=type(value).__name__
        result={"type":family,"name":value.name}
        if family=="EnergyRecoveryVentilator":result.update(heating=value.heating_efficiency,cooling=value.cooling_efficiency)
        elif family=="PhotoVoltaicPanel":result.update(area=value.area,efficiency=value.efficiency,azimuth=value.azimuth,tilt=value.tilt)
        elif family=="WindTurbine":result.update(capacity=value.capacity,axis=value.type)
        else:result.update(source=getattr(getattr(value,"source",None),"name",None),capacity=getattr(value,"capacity",None))
        return result
    supplies=hvac.SupplySystem.TYPE_MAPPER
    kinds={**supplies,"energy_recovery_ventilator":hvac.VentilationSystem,"photovoltaic_panel":hvac.PhotoVoltaicSystem,"wind_turbine":hvac.WindTurbineSystem}
    symbols={symbol for family in kinds.values() for symbol in (family.__name__,family.__name__+".__init__",family.__name__+".to_dragon")} | {"SupplySystem","SupplySystem.TYPE_MAPPER"}
    files=[(repository/"fixtures/simple-dragon/0.8.2/grm"/(upstream/lock["fixtures"][key]).name) for key in ("ashrae_140_modified_grm","kitchen_sink_grm")]
    files+=sorted((repository/"fixtures/compatibility/0.8.1").glob("*.grm"))
    if len(files)!=8:raise ValueError("Expected eight maintained HVAC model scenarios.")
    cases=[]
    for file in files:
        raw=json.loads(file.read_bytes()); resources=raw["resources"]
        model=GreenRetrofitModel.from_grjson(str(file));dragon=model.to_dragon()
        graph={r["id"]:hvac.SourceSystem.TYPE_MAPPER[tag].from_json(SimpleNamespace(**r)) for tag,rs in resources["source_systems"].items() for r in rs}
        low_sources={key:value.to_dragon() for key,value in graph.items()}
        typed=[]
        for section in ("supply_systems","ventilation_systems","renewable_energy_systems"):
            for tag,records in resources.get(section,{}).items():
                cls=kinds[tag]
                for data in records:
                    node=SimpleNamespace(**data)
                    value=cls.from_json(node,graph) if section=="supply_systems" else cls.from_json(node)
                    # Invoke the current constructor directly, with the public values read from the same resource.
                    args={name:getattr(value,name) for name in inspect.signature(cls).parameters if name!="ID"}
                    direct=cls(**args,ID=data["id"]); first=cls(**args);second=cls(**args)
                    if first.ID==second.ID or value.ID!=direct.ID:raise ValueError("Unexpected identifier contract.")
                    state={"name":direct.name,"id":direct.ID}
                    if section=="supply_systems":
                        state.update(source=None if isinstance(direct.source,hvac.NoneSource) else direct.source.ID,heat=direct.heatable,cool=direct.coolable,capacity=getattr(direct,"capacity",None))
                        made=direct.to_dragon(low_sources)
                    elif tag=="energy_recovery_ventilator":
                        state.update(flow=direct.airflow_rate,heating=direct.heating_efficiency,cooling=direct.cooling_efficiency)
                        made=direct.to_dragon()
                    elif tag=="photovoltaic_panel":
                        state.update(area=direct.area,efficiency=direct.efficiency,azimuth=direct.azimuth,tilt=direct.tilt)
                        made=direct.to_dragon()
                    else:
                        state.update(capacity=direct.capacity,axis=direct.type)
                        made=direct.to_dragon()
                    typed.append({"family":cls.__name__,"tag":tag,"section":section,"explicit":state,"auto_distinct":first.ID!=second.ID,"direct":low(made)})
        zones=[]
        for z in dragon.zone:
            zones.append({"name":z.name,"supplies":[] if z.supply is None else [low(term) for term in z.supply.systems],
                          "ventilation":None if z.ventilation is None else low(z.ventilation)})
        cases.append({"model":file.relative_to(repository).as_posix(),"model_sha256":digest(file.read_bytes()),"resources":typed,"zones":zones,
                      "panels":[low(v) for v in dragon.pv],"wind":[low(v) for v in dragon.wt]})
    hashes={r["symbol"]:r["symbol_hash"] for r in inv["symbols"] if r["path"]==path and r["symbol"] in symbols}
    if len(hashes)!=29 or set(kinds.values())!={kinds[r["tag"]] for c in cases for r in c["resources"]}:
        raise ValueError("Current terminal/ventilation/renewable coverage is incomplete.")
    base=hvac.SupplySystem();base.name="mutable base probe"
    wind_boundaries=[]
    for capacity,axis in ((0,"horizontal"),(-1,"vertical"),(315,"invalid"),(250.5,"vertical"),(1,"horizontal")):
        try:
            turbine=hvac.WindTurbineSystem("boundary",capacity,axis,ID="wind-boundary")
        except (ValueError,TypeError) as error:
            wind_boundaries.append({"capacity":capacity,"axis":axis,"error":type(error).__name__})
        else:
            wind_boundaries.append({"capacity":capacity,"axis":axis,"value":low(turbine.to_dragon())})
    payload={"wind_boundaries":wind_boundaries,"base_mutable":base.name=="mutable base probe","schema":"dragons.python-reference.current-terminal-models.v1","upstream_commit":commit,"source":path,"symbols":hashes,"mapper":{k:v.__name__ for k,v in supplies.items()},"cases":cases}
    with output.open("wb") as stream,gzip.GzipFile(mode="wb",filename="",mtime=0,fileobj=stream) as target:
        target.write(json.dumps(payload,sort_keys=True,separators=(",",":"),allow_nan=False,ensure_ascii=False).encode())


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for name in ("repository-root","upstream-root","output"):parser.add_argument("--"+name,type=Path,required=True)
    args=parser.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(args.repository_root,args.upstream_root,args.output)
