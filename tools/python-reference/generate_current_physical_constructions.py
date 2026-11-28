"""Exercise current physical layer assemblies, native conversion inputs and Korean regulation lookups."""
import argparse
from datetime import datetime
import gzip
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys
from types import SimpleNamespace


def generate(repository, upstream, output):
    from epsimple.core import construction as c

    lock=json.loads((repository/"upstream/main.lock.json").read_bytes())
    inventory=json.loads((repository/"upstream/main/public-symbol-inventory.json").read_bytes())
    path="src/epsimple/core/construction.py"
    source=(upstream/path).resolve()
    commit=subprocess.check_output(["git","-C",str(upstream),"rev-parse","HEAD"],text=True).strip()
    if (Path(c.__file__).resolve()!=source or commit!=lock["commit"] or commit!=inventory["upstream_commit"] or
            "sha256:"+hashlib.sha256(source.read_bytes()).hexdigest()!=next(f["content_hash"] for f in inventory["files"] if f["path"]==path)):
        raise ValueError("Expected the exact pinned upstream construction source.")
    c.Material.load_DB()
    c.SurfaceConstruction.load_DB()
    def layers(value):
        return [{"name":mat.name,"conductivity":mat.conductivity,"density":mat.density,"specific_heat":mat.specific_heat,"thickness":thickness}
                for mat,thickness in value.layers]
    def data(value):
        return {"layers":layers(value),"name":value.name,"position":value.vintage_layer_position,"u":value.get_U()}
    def attempt(call):
        try: return {"value":call()}
        except (TypeError,ValueError,KeyError) as e: return {"error":type(e).__name__}
    grm=upstream/lock["fixtures"]["ashrae_140_modified_grm"]
    raw=json.loads(grm.read_bytes())
    records=raw["resources"]["surface_constructions"]
    nodes=lambda item:json.loads(json.dumps(item),object_hook=lambda d:SimpleNamespace(**d))
    materials={x["id"]:c.Material.from_json(nodes(x)) for x in raw["resources"]["materials"]}
    defined=[]
    for record in records:
        value=c.SurfaceConstruction.from_json(nodes(record),materials)
        reverse=value.reversed()
        dragon=value.to_dragon(material_dict={})
        defined.append({"record":record,"value":data(value),"id":value.ID,"reverse":data(reverse),"reverse_id":reverse.ID,
                        "dictionary":value.to_dict(),"dragon_name":dragon.name,
                        "dragon_layers":[{"name":e.material.name,"thickness":e.thickness} for e in dragon.layers]})
    template=records[0]
    positions=[]
    for pos in (None,"inside","outside","invalid"):
        inp=dict(template,vintage_layer_position=pos)
        value=attempt(lambda: c.SurfaceConstruction.from_json(nodes(inp),materials))
        positions.append({"input":pos,"result":value if "error" in value else {"position":value["value"].vintage_layer_position,"reverse":value["value"].reversed().vintage_layer_position}})
    concrete=c.Material.get_DB("concrete")
    extra=c.SurfaceConstruction("filtered",concrete,0,concrete,-0.01,concrete,0.1)
    generated=[c.SurfaceConstruction("key",concrete,0.1) for _ in range(2)]
    construction={"filtered":layers(extra),"empty":len(c.SurfaceConstruction("empty").layers),
                  "auto_distinct":generated[0].ID!=generated[1].ID,"invalid_pair":attempt(lambda:c.SurfaceConstruction("bad",concrete))}
    simple=[]
    for u in (0.32,4.6,8.0):
        out=attempt(lambda:c.SurfaceConstruction.create_simply("simple",u,ID="simple-opaque"))
        simple.append({"input":u,"result":out if "error" in out else data(out["value"])})
    inner=c.SurfaceConstruction.create_default_innerwall()
    # Enumerate each embedded regulation row, including its chosen U and material thicknesses.
    db_rows=[]
    for key,expected in c.SurfaceConstruction._DB.items():
        actual=c.SurfaceConstruction.get_DB(key)
        if expected is not actual: raise ValueError("Unstable Python regulation lookup.")
        db_rows.append({"key":list(key),"u":actual.get_U(),"id":actual.ID,"thickness":[x[1] for x in actual.layers]})
    climate=next(r["key"][-1] for r in db_rows if r["key"][0] == max(x["key"][0] for x in db_rows) and r["key"][-1] != db_rows[-1]["key"][-1])
    lookups=[]
    for vintage in (datetime(1800,1,1), datetime(1900,1,1), datetime(2006,1,1), datetime(2024,9,1)):
        for type_ in (c.SurfaceType.WALL,c.SurfaceType.CEILING,c.SurfaceType.FLOOR):
            for state in (c.SurfaceBoundaryCondition.OUTDOOR,c.SurfaceBoundaryCondition.GROUND,c.SurfaceBoundaryCondition.ADIABATIC):
                for radiant,housing in ((False,False),(True,True)):
                    opts=dict(is_radiant_floor=radiant,is_multifamily_housing=housing)
                    key=attempt(lambda:list(c.SurfaceConstruction.get_regulation_key(vintage,type_,state,climate,**opts)))
                    selected=attempt(lambda:c.SurfaceConstruction.get_regulated_construction(vintage,type_,state,climate,**opts).get_U())
                    lookups.append({"date":vintage.strftime("%Y-%m-%d"),"type":type_.name,"state":state.name,"climate":climate,
                                    "radiant":radiant,"housing":housing,"key":key,"selected":selected})
    def from_bound(label):
        return {"null":None,"negative":-1.0,"zero":0.0,"tiny":math.nextafter(0,1),"mid":0.44,
                "below_one":math.nextafter(1,0),"one":1.0,"nan":math.nan,"infinity":math.inf,"ordinary":1.7}[label]
    windows=[]
    for prop,labels in (("u",("negative","zero","tiny","ordinary","nan","infinity")),("g",("null","negative","zero","tiny","mid","below_one","one","nan","infinity"))):
        for label in labels:
            obj=c.FenestrationConstruction("window",1.7,0.44,ID="window")
            result=attempt(lambda:setattr(obj,prop,from_bound(label)))
            value=getattr(obj,prop)
            windows.append({"prop":prop,"input":label,"error":result.get("error"),"value":str(value) if value is not None and not math.isfinite(value) else value,"transparent":obj.is_transparent})
    groups={
       "assemblies":["SurfaceConstruction","SurfaceConstruction.__init__","SurfaceConstruction.ID","SurfaceConstruction.from_json",
                     "SurfaceConstruction.reversed","SurfaceConstruction.to_dict","SurfaceConstruction.to_dragon","SurfaceConstruction.vintage_layer_position"],
       "simple":["SurfaceConstruction.create_simply"],"inner":["SurfaceConstruction.create_default_innerwall"],
       "db":["SurfaceConstruction.get_DB","SurfaceConstruction.load_DB"],
       "regulation":["SurfaceConstruction.get_regulation_key","SurfaceConstruction.get_regulated_construction"],
       "windows":["FenestrationConstruction.u","FenestrationConstruction.g","FenestrationConstruction.is_transparent"]}
    names={s for group in groups.values() for s in group}
    symbols={r["symbol"]:r["symbol_hash"] for r in inventory["symbols"] if r["path"]==path and r["symbol"] in names}
    payload={"schema":"dragons.python-reference.current-physical-constructions.v1","upstream_commit":commit,"source":path,"symbols":symbols,"groups":groups,
             "assemblies":defined,"construction":construction,"positions":positions,"simple":simple,"inner":data(inner),"db":db_rows,
             "db_dates":[d.strftime("%Y%m%d") for d in c.SurfaceConstruction.REGULATION_DATES],"regulation":lookups,"windows":windows}
    with output.open("wb") as stream,gzip.GzipFile(filename="",mode="wb",fileobj=stream,mtime=0) as archive:
        archive.write(json.dumps(payload,sort_keys=True,allow_nan=False,separators=(",",":"),ensure_ascii=False).encode())


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for option in ("repository-root","upstream-root","output"):
        parser.add_argument("--"+option,type=Path,required=True)
    args=parser.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(args.repository_root,args.upstream_root,args.output)
