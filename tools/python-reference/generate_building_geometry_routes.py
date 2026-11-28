"""Follow public GRM geometry, resource lookup and conversion through the pinned Python models."""

import argparse
from copy import deepcopy
import gzip
import hashlib
import json
import math
from pathlib import Path
import tempfile


def xyz(vertex):
    return [float(vertex.x), float(vertex.y), float(vertex.z)]


def graph(model):
    zones = []
    for zone in model.zone:
        surfaces = []
        for surface in zone.surface:
            openings = [{"id": f.ID, "name": f.name, "kind": type(f).__name__, "area": f.area,
                         "construction": f.construction.ID, "blind": getattr(f, "blind", None)}
                        for f in surface.fenestrations]
            surfaces.append({"id": surface.ID, "name": surface.name, "type": surface.type,
                             "boundary": surface.boundary, "area": surface.area, "azimuth": surface.azimuth,
                             "construction": surface.construction.ID, "reflectance": surface.reflectance,
                             "adjacent": getattr(surface.adjacent_zone, "ID", None), "openings": openings})
        zones.append({"id": zone.ID, "name": zone.name, "height": zone.height, "profile": zone.profile.ID,
                      "supplies": [s.ID for s in zone.supply_systems], "surfaces": surfaces})
    return zones


def converted_graph(model):
    dragon = model.to_dragon()
    result = []
    for zone in dragon.zone:
        for surface in zone.surface:
            result.append({"zone": zone.name, "id": surface.name, "type": str(surface.type),
                           "area": surface.area, "normal": xyz(surface.normal),
                           "vertices": [xyz(v) for v in surface.vertex],
                           "adjacent": getattr(surface.adjacent, "name", None),
                           "boundary": "surface" if surface.adjacent else str(surface.boundary),
                           "openings": [{"id": o.name, "kind": type(o).__name__, "area": o.area}
                                        for o in surface.window + surface.door]})
    return result


def boundary_cases(original, document, directory):
    zone = document["building"]["floors"][0]["zones"][0]
    wall = next(i for i,s in enumerate(zone["surfaces"]) if s["type"] == "wall" and s["boundary_condition"] == "outdoors")
    scenarios = [
        ("height", -1), ("height", 0), ("height", 0.001), ("height", 3.5),
        ("area", -1), ("area", 0), ("area", 0.001), ("area", 11.5),
        ("azimuth", None), ("azimuth", -0.001), ("azimuth", 0), ("azimuth", 180),
        ("azimuth", math.nextafter(360, 0)), ("azimuth", 360),
        ("coolroof_reflectance", 0), ("coolroof_reflectance", 0.7), ("coolroof_reflectance", 1), ("coolroof_reflectance", 1.01),
    ]
    result = []
    for field, value in scenarios:
        data = deepcopy(document)
        updated = data["building"]["floors"][0]["zones"][0]
        node = updated if field == "height" else updated["surfaces"][wall]
        node[field] = value
        path = directory / "mutated.grm"
        path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
        optical = None
        try:
            checked = original.GreenRetrofitModel.from_grjson(str(path))
            key = "reflectance" if field == "coolroof_reflectance" else field
            observed = getattr(checked.zone[0] if field == "height" else checked.zone[0].surface[wall], key)
            if field == "coolroof_reflectance":
                physical = checked.to_dragon().zone[0].surface[wall].construction.layers[0].material
                optical = [physical.solar_absorptance, physical.thermal_absorptance]
        except (TypeError, ValueError):
            observed = None
        result.append({"field":field, "value":value, "index":wall, "observed":observed, "outer_layer":optical})
    return result


def constructor_cases(original, building):
    from epsimple.core import shape
    z = building.zone[0]
    wall = next(s for s in z.surface if s.type == "wall" and s.boundary == "outdoors")
    make_surface = lambda: shape.Surface(wall.name, wall.type, wall.boundary, wall.area,
        wall.azimuth, wall.construction, [])
    make_zone = lambda: shape.Zone(z.name, z.height, [], z.profile, z.light_density)
    generated = {}
    for name, factory in (("Surface", make_surface), ("Zone", make_zone)):
        first, second = factory(), factory()
        generated[name] = {"different_instances":first.ID != second.ID, "retains_id":first.ID == first.ID}
    openings = [f for zone in building.zone for surface in zone.surface for f in surface.fenestrations]
    transparent = next(f.construction for f in openings if f.construction.is_transparent)
    opaque = next(f.construction for f in openings if not f.construction.is_transparent)
    trials = []
    for cls in (shape.Door, shape.Window, shape.GlassDoor):
        for construction in (opaque, transparent):
            try:
                opening = cls("opening", 0.75, construction, ID="opening")
                accepted = opening.construction is construction
            except ValueError:
                accepted = False
            trials.append({"kind":cls.__name__, "construction":construction.ID, "accepted":accepted})
    return {"automatic_ids":generated, "openings":trials}


def main():
    parser = argparse.ArgumentParser()
    for name in ("repository-root", "upstream-root", "output"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    from epsimple.core import model as original
    if Path(original.__file__).resolve() != args.upstream_root.resolve() / "src/epsimple/core/model.py":
        raise ValueError("GRM must be loaded from the pinned upstream source.")
    repo = args.repository_root
    manifest = json.loads((repo / "fixtures/compatibility/cases.json").read_bytes())
    models = []
    for name in sorted({c["input_grm"] for c in manifest["cases"]}):
        path = repo / name
        model = original.GreenRetrofitModel.from_grjson(str(path))
        unique = {v:list(getattr(model, "get_unique_" + v)()) for v in
                  ("materials", "surface_constructions", "fenestration_constructions", "profiles")}
        unique["sources"] = [s.ID for s in model.source_system]
        models.append({"file": name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest(), "name": model.name,
                       "zones": graph(model), "converted": converted_graph(model), "unique": unique})
    control = next(x["file"] for x in models if "ASHRAE" in x["file"])
    with tempfile.TemporaryDirectory() as tmp:
        boundaries = boundary_cases(original, json.loads((repo / control).read_bytes()), Path(tmp))
    test_file = next(x["file"] for x in models if "dx-erv-pv-openings" in x["file"])
    construction = constructor_cases(original, original.GreenRetrofitModel.from_grjson(str(repo / test_file)))
    data = {"constructor_file":test_file, "constructors":construction, "upstream_commit": manifest["upstream_commit"], "models": models,
            "control":control, "boundaries":boundaries}
    args.output.write_bytes(gzip.compress(json.dumps(data, ensure_ascii=False, sort_keys=True,
        separators=(",", ":"), allow_nan=False).encode() + b"\n", mtime=0))


if __name__ == "__main__":
    main()
