"""Exercise IDragon's current standalone surface, glazing-device and zone IDF production."""
import argparse
import gzip
import hashlib
import importlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
from types import SimpleNamespace


def generate(repository, upstream, output):
    package="idragon.dragon"
    modules={name:importlib.import_module(package+"."+name) for name in ("construction","shape","profile","hvac","model")}
    modules["dragon"]=importlib.import_module(package)
    mods=SimpleNamespace(**modules)
    path="src/idragon/dragon/shape.py";source=(upstream/path).resolve()
    inv=json.loads((repository/"upstream/main/public-symbol-inventory.json").read_bytes())
    commit=subprocess.check_output(["git","-C",str(upstream),"rev-parse","HEAD"],text=True).strip()
    if (Path(mods.shape.__file__).resolve()!=source or commit!=inv["upstream_commit"] or
            "sha256:"+hashlib.sha256(source.read_bytes()).hexdigest()!=next(f["content_hash"] for f in inv["files"] if f["path"]==path)):
        raise ValueError("Expected the pinned current IDragon shape module.")
    from idragon.constants import PackageInfo
    version=".".join(map(str,PackageInfo.VERSION))
    specs=json.loads(gzip.decompress((repository/f"fixtures/reference/python-{version}/idd-26.2.0.schema.json.gz").read_bytes()))
    if specs["upstream_commit"]!=commit:raise ValueError("Expected official IDD for the current upstream version.")
    defaults={obj["name"]:[f["default_value"] for f in obj["fields"]] for obj in specs["objects"]}
    def scalar(field):
        kind=field["kind"]
        if kind=="none":return None
        if kind=="float":return float.fromhex(field["hex"])
        if kind in ("int","str","bool"):return field["value"]
        raise ValueError("Unsupported scalar: "+kind)
    names={"Blind.to_idf_object","Shade.to_idf_object","Surface.to_idf_object","Zone.to_idf_hvac_default_object","Zone.to_idf_load_object","Zone.to_idf_object","Zone.is_conditioned"}
    cases=[]
    for family in ("shading-material","surface","zone"):
        label="dragon-shape-"+family+"-to-idf-object"
        suite=runpy.run_path(str(repository/"tools/python-reference"/("generate_"+label.replace("-","_")+"_oracle.py")))
        old=json.loads((repository/"fixtures/reference/python-0.7.0"/(label+"-oracle.json")).read_bytes())
        for i,item in enumerate(old["cases"]):
            facts=suite["_execute_case"](item["id"],mods)
            if family=="shading-material":
                if facts!=item["python"]["facts"]:raise ValueError("Review changed shading-device validation or IDF fields.")
                cases.append({"family":family,"index":i,"symbol":item["symbol"],"id":item["id"],"python":{"facts":facts}})
                continue
            output_objects=facts["emission"]["first_output" if family=="zone" else "first_object_records"]
            records=[]
            for obj in output_objects:
                if obj.get("kind")=="trace-token":continue
                type_=obj["object_type"]
                fields=[[v["name"],scalar(v["value"])] for v in obj["ordered_fields"]]
                while fields and fields[-1][1] is None:fields.pop()
                records.append({"type":type_,"fields":fields})
            entry={"family":family,"index":i,"symbol":item.get("symbol","Surface.to_idf_object"),"id":item["id"],"objects":records,
                   "traces":[obj.get("token",obj) for obj in output_objects if obj.get("kind")=="trace-token"]}
            if family=="zone" and i>=6:
                entry["surfaces"]=[s["label"] for s in facts["input_context"]["surfaces"]]
            if family=="zone" and i<3:
                z=suite["_hvac_zone"](mods,"conditioned",with_supply=i!=2,with_availability=i!=1)
                entry["conditioned"]=z.is_conditioned
            cases.append(entry)
    used={o["type"] for c in cases for o in c.get("objects",[])}
    payload={"schema":"dragons.python-reference.current-shape-idf.v1","upstream_commit":commit,"source":path,"symbols":{r["symbol"]:r["symbol_hash"] for r in inv["symbols"] if r["path"]==path and r["symbol"] in names},
             "cases":cases,"defaults":{k:defaults[k] for k in sorted(used)}}
    with output.open("wb") as stream,gzip.GzipFile(mode="wb",filename="",mtime=0,fileobj=stream) as target:
        target.write(json.dumps(payload,sort_keys=True,separators=(",",":"),ensure_ascii=False,allow_nan=False).encode())


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for name in ("repository-root","upstream-root","output"):parser.add_argument("--"+name,type=Path,required=True)
    args=parser.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(args.repository_root,args.upstream_root,args.output)
