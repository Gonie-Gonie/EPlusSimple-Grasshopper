"""Observe complete source, cooling tower, generator-loop and compressor-curve emissions."""

import argparse
import hashlib
import importlib.util
import json
import os
import subprocess
import sys
from enum import Enum
from pathlib import Path


def rows(items):
    result = []
    for item in items:
        values = list(item.data.values())
        while values and values[-1] in (None, ""):
            values.pop()
        result.append({"type":item.idd.name, "fields":["" if v is None else v for v in values]})
    return result


def state(obj):
    fields = ("name","cop","capacity","compressor","coolingtower","heatsource","fuel","heating_cop","cooling_cop",
              "heating_capacity","cooling_capacity","efficiency","pump_efficiency","setpoint_temperature","maximum_operating_pressure","degree_of_subcooling")
    result = {}
    for key in fields:
        if hasattr(obj,key):
            val=getattr(obj,key)
            if isinstance(val,Enum):val=val.value
            if key in ("heatsource","coolingtower"):val=val.name
            result[key]=val
    return result


def generate(repo,upstream,output):
    from idragon.dragon import hvac
    path="src/idragon/dragon/hvac.py"
    inventory=json.loads((repo/"upstream/main/public-symbol-inventory.json").read_bytes())
    lock=json.loads((repo/"upstream/main.lock.json").read_bytes())
    pin=subprocess.check_output(["git","-C",upstream,"rev-parse","HEAD"],text=True).strip()
    source_hash="sha256:"+hashlib.sha256((upstream/path).read_bytes()).hexdigest()
    if (pin!=lock["commit"] or pin!=inventory["upstream_commit"] or Path(hvac.__file__).resolve()!=upstream/path or
            source_hash!=next(v["content_hash"] for v in inventory["files"] if v["path"]==path)):
        raise ValueError("Expected the current locked plant equipment source.")
    helper=repo/"tools/python-reference/generate_main_hvac_plant_names.py"
    spec=importlib.util.spec_from_file_location("plant_name_inputs",helper)
    sample=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(sample)
    sources=[];towers=[]
    targets={"SourceSystem","SourceSystem.to_idf_object","CoolingTower","CoolingTower.__init__","CoolingTower.to_idf_object",
             "CoolingTower.to_idf_main_object","Boiler.to_idf_object_as_generator","CompressorType.to_idf_curve_object"}
    for name,capacity in (("Library A",None),("East-Wing_2",42000.75)):
        tower=hvac.OpenSingleSpeedCoolingTower("Source tower",capacity)
        for system,compressor in sample.source_catalog(hvac,name,capacity,tower):
            family=type(system).__name__
            emission=rows(system.to_idf_object())
            if emission!=rows(system.to_idf_object()):raise ValueError("Nondeterministic source emission "+family)
            entry={"class":family,"name":name,"compressor":compressor,"capacity":capacity,"state":state(system),"objects":emission}
            if family=="Chiller":entry["curves"]=rows(system.compressor.to_idf_curve_object(system))
            if family=="AbsorptionChiller":entry["generator"]=rows(system.heatsource.to_idf_object_as_generator(system))
            sources.append(entry)
            targets.update((family,family+".__init__",family+".to_idf_object"))
        for family in ("OpenSingleSpeedCoolingTower","OpenTwoSpeedCoolingTower","ClosedSingleSpeedCoolingTower","ClosedTwoSpeedCoolingTower"):
            tower=getattr(hvac,family)("Condenser "+name,capacity)
            chiller=hvac.Chiller(name,4.5,capacity,hvac.CompressorType.TURBO,tower)
            towers.append({"class":family,"name":name,"capacity":capacity,"state":state(tower),
                "main":rows(tower.to_idf_main_object(chiller)),"objects":rows(tower.to_idf_object(chiller))})
            targets.update((family,family+".to_idf_main_object"))
    # Domain boundary of the actual constructors, independent of downstream EnergyPlus input validation.
    tower=hvac.OpenSingleSpeedCoolingTower("Bad",-1)
    bad_sources=list(sample.source_catalog(hvac,"Bad",-1,tower))
    rejected={type(obj).__name__:(obj.heating_capacity if isinstance(obj,hvac.HeatPump) else obj.capacity) for obj,_ in bad_sources}
    rejected.update({family:getattr(hvac,family)("Bad",-1).capacity for family in {v["class"] for v in towers}})
    hashes={v["symbol"]:v["symbol_hash"] for v in inventory["symbols"] if v["symbol"] in targets and v["path"]==path}
    if set(hashes)!=targets:raise ValueError("Missing source/tower emission declaration.")
    result={"schema":"dragons.python-reference.main-hvac-plant-equipment.v1","upstream_commit":pin,"source":path,"source_sha256":source_hash,
        "symbols":hashes,"sources":sources,"towers":towers,"negative_capacities":dict(sorted(rejected.items()))}
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps(result,sort_keys=True,ensure_ascii=False,separators=(",",":"),allow_nan=False)+"\n",encoding="utf-8",newline="\n")


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--repository-root",type=Path,required=True)
    p.add_argument("--upstream-root",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    a=p.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise SystemExit("Run the locked CPython environment.")
    generate(a.repository_root.resolve(),a.upstream_root.resolve(),a.output.resolve())
