"""Compare current geometry from the public IDragon shape API, including centroid and graph boundaries."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def generate(repository, upstream, output):
    from idragon.dragon import shape as s, construction as c
    path="src/idragon/dragon/shape.py"
    source=(upstream/path).resolve()
    inventory=json.loads((repository/"upstream/main/public-symbol-inventory.json").read_bytes())
    commit=subprocess.check_output(["git","-C",str(upstream),"rev-parse","HEAD"],text=True).strip()
    if (Path(s.__file__).resolve()!=source or commit!=inventory["upstream_commit"] or
            "sha256:"+hashlib.sha256(source.read_bytes()).hexdigest()!=next(f["content_hash"] for f in inventory["files"] if f["path"]==path)):
        raise ValueError("Expected the current pinned shape module.")
    def xyz(point):return [point.x,point.y,point.z]
    def vertices(coords):return [s.Vertex(*v) for v in coords]
    def make(name,points):return s.Surface(name,s.SurfaceType.WALL,c.NoMassConstruction("wall",1.2),s.SurfaceBoundaryCondition.OUTDOOR,points)
    def outcome(fn):
        try:return {"value":fn()}
        except (TypeError,ValueError,ZeroDivisionError) as exc:return {"error":type(exc).__name__}
    rect=[[0,0,0],[4,0,0],[4,0,3],[0,0,3]]
    concave=[[1,0,1],[1,0,2],[0,0,2],[0,0,0],[3,0,0],[3,0,1]]
    polygons=[]
    for label,coords in (("rectangle",rect),("reverse",list(reversed(rect))),("concave",concave),("reflex",concave[-1:]+concave[:-1]),
                         ("warped",[[0,0,0],[4,0,0],[4,0,3],[0,0.02,3]]),("two",rect[:2]),
                         ("crossed",[[0,0,0],[4,0,3],[4,0,0],[0,0,3]]),("collinear",[[0,0,0],[1,0,0],[2,0,0]])):
        points=vertices(coords)
        def observe():
            value=make(label,points)
            return {"points":[xyz(v) for v in value.vertex],"area":value.area,"normal":xyz(value.normal),
                    "same_coordinates":all(a is b for a,b in zip(points,value.vertex))}
        polygons.append({"name":label,"input":coords,"result":outcome(observe)})
    plane=[]
    for name,coords in (("empty",[]),("triangle",rect[:3]),("plane",rect),("warped",[[0,0,0],[1,0,0],[0,1,0],[1,1,0.001]]),
                        ("threshold",[[0,0,0],[1,0,0],[0,1,0],[1,1,1e-9]]),("collinear-first",[[0,0,0],[1,0,0],[2,0,0],[1,1,0],[1,2,1]])):
        plane.append({"name":name,"input":coords,"result":outcome(lambda:s.Vertex.are_coplanar(*vertices(coords)))})
    v=s.Vertex(0.1,-2,3);before=xyz(v);v.x=9;after=xyz(v)
    bounds=[]
    for area in (-1,0,0.75,3,6,12,13):
        face=make("a",vertices(rect))
        bounds.append({"area":area,"result":outcome(lambda:[xyz(v) for v in face.get_subsurface(area)])})
    first=make("first",vertices(rect));second=make("second",vertices(list(reversed(rect))))
    first.boundary=second
    reciprocal=first.adjacent is second and second.adjacent is first and first.boundary is second and second.boundary is first
    first.boundary=s.SurfaceBoundaryCondition.GROUND
    unlinked=first.adjacent is None and first.boundary is s.SurfaceBoundaryCondition.GROUND
    stale=second.adjacent is first
    first.boundary=first
    adj={"reciprocal":reciprocal,"unlinked":unlinked,"stale_reverse":stale,"self_link":first.adjacent is first}
    names={"Vertex","Vertex.are_coplanar","Surface","Surface.vertex","Surface.normal","Surface.area","Surface.get_subsurface","Surface.boundary","Surface.adjacent"}
    symbols={r["symbol"]:r["symbol_hash"] for r in inventory["symbols"] if r["path"]==path and r["symbol"] in names}
    payload={"schema":"dragons.python-reference.current-polygon-boundaries.v1","upstream_commit":commit,"source":path,"symbols":symbols,"polygons":polygons,
             "coplanarity":plane,"vertex":{"before":before,"after":after},"subsurfaces":bounds,"adjacency":adj}
    output.write_text(json.dumps(payload,sort_keys=True,ensure_ascii=False,allow_nan=False,indent=2)+"\n",encoding="utf8",newline="\n")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for name in ("repository-root","upstream-root","output"):parser.add_argument("--"+name,type=Path,required=True)
    args=parser.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(args.repository_root,args.upstream_root,args.output)
