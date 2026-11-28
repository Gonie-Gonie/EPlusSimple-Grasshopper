"""Observe the current special-construction identities before and after model-context conversion."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def generate(repository, upstream, output):
    from epsimple.core import construction as c
    from epsimple.core.model import GreenRetrofitModel
    lock=json.loads((repository/"upstream/main.lock.json").read_bytes())
    inventory=json.loads((repository/"upstream/main/public-symbol-inventory.json").read_bytes())
    path="src/epsimple/core/construction.py"
    source=(upstream/path).resolve()
    commit=subprocess.check_output(["git","-C",str(upstream),"rev-parse","HEAD"],text=True).strip()
    if (Path(c.__file__).resolve()!=source or commit!=lock["commit"] or commit!=inventory["upstream_commit"] or
            "sha256:"+hashlib.sha256(source.read_bytes()).hexdigest()!=next(f["content_hash"] for f in inventory["files"] if f["path"]==path)):
        raise ValueError("Expected the current pinned construction module.")
    cases=[]
    with tempfile.TemporaryDirectory() as folder:
        for cls, marker, ref, zone_target in ((c.OpenConstruction,"@open","kitchen_sink_grm",True),
                        (c.VintageConstruction,"@vintage_regulation","ashrae_140_modified_grm",False),
                        (c.CurrentConstruction,"@current_regulation","ashrae_140_modified_grm",False)):
            file=upstream/lock["fixtures"][ref]
            raw=json.loads(file.read_bytes())
            surfaces=[s for f in raw["building"]["floors"] for z in f["zones"] for s in z["surfaces"]]
            selected=next(s for s in surfaces if (s["boundary_condition"]=="zone" and s["type"]=="wall") if zone_target) if zone_target else next(s for s in surfaces if s["type"]=="floor")
            selected["construction_id"]=marker
            location=Path(folder)/"marker.grm"
            location.write_text(json.dumps(raw,ensure_ascii=False),encoding="utf8")
            model=GreenRetrofitModel.from_grjson(str(location))
            surf=next(s for z in model.zone for s in z.surface if s.ID==selected["id"])
            value=surf.construction
            first=value.to_dragon()
            same=value is cls() and value is cls.__new__(cls)
            cases.append({"type":cls.__name__,"marker":marker,"model":file.name,"surface":selected["id"],"model_sha256":"sha256:"+hashlib.sha256(file.read_bytes()).hexdigest(),
                          "id":value.ID, "same":same,"special":isinstance(value,c.SpecialConstruction),"empty_materials":value.get_unique_materials()=={},
                          "reversed_is_same":value.reversed() is value,
                          "direct":None if first is None else {"type":type(first).__name__,"name":first.name,"ach":first.ACH}})
            dragon=model.to_dragon()
            target=next(s for s in dragon.surfaces if s.name==selected["id"])
            physical=target.construction
            cases[-1]["resolved"]={"name":physical.name,"type":type(physical).__name__}
            if first is not None: cases[-1]["resolved"]["ach"]=physical.ACH
            else: cases[-1]["resolved"]["layers"]=[{"id":l.material.name,"thickness":l.thickness,"conductivity":l.material.conductivity} for l in physical.layers]
    families={"SpecialConstruction","OpenConstruction","CurrentConstruction","VintageConstruction"}
    symbols={r["symbol"]:r["symbol_hash"] for r in inventory["symbols"] if r["path"]==path and r["symbol"].split(".")[0] in families}
    payload={"schema":"dragons.python-reference.current-construction-markers.v1","upstream_commit":commit,"source":path,"symbols":symbols,"cases":cases}
    output.write_text(json.dumps(payload,ensure_ascii=False,sort_keys=True,indent=2)+"\n",encoding="utf8",newline="\n")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for name in ("repository-root","upstream-root","output"):parser.add_argument("--"+name,type=Path,required=True)
    args=parser.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(args.repository_root,args.upstream_root,args.output)
