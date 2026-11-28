"""Exercise current IDragon terminal constructors, group membership and equipment naming."""

import argparse
import copy
import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path
from types import SimpleNamespace


def products(h):
    tower = h.OpenSingleSpeedCoolingTower("Tower", 10000)
    sources = {
        "HP": h.HeatPump("HP", h.Fuel.ELECTRICITY, 3, 3),
        "Boiler": h.Boiler("Boiler", h.Fuel.NATURALGAS, 0.9, 12000),
        "Steam": h.SteamBoiler("Steam", h.Fuel.NATURALGAS, 0.85, 12000),
        "District heat": h.DistrictHeating("District heat"),
        "District cool": h.DistrictCooling("District cool"),
        "Chiller": h.Chiller("Chiller", 4, 12000, h.CompressorType.TURBO, tower),
        "Absorption": h.AbsorptionChiller("Absorption", 0.8, 12000, h.Boiler("Gen", h.Fuel.NATURALGAS, 0.9), tower),
    }
    choices = {
        "DXIndoorUnit": ("HP",), "FanCoilUnit": ("District heat", "District cool", "Boiler", "Chiller", "Absorption"),
        "Radiator": ("Boiler", "District heat", "Steam"), "ElectricRadiator": (None,),
        "RadiantFloor": ("Boiler", "District heat"), "ElectricRadiantFloor": (None,),
    }
    for explicit in (False, True):
        for family, inputs in choices.items():
            for source_name in inputs:
                source = sources.get(source_name)
                name = f"{family} {source_name or 'electric'} {'custom' if explicit else 'basic'}"
                kwargs = {}
                if source is not None:
                    kwargs["source"] = source
                if family in ("ElectricRadiator", "Radiator"):
                    kwargs["capacity"] = 2450.5 if explicit else None
                if explicit:
                    if family in ("DXIndoorUnit", "FanCoilUnit"):
                        kwargs.update(fan_efficiency=0.81, fan_pressure=130, motor_efficiency=0.92)
                    if family in ("ElectricRadiator", "Radiator"):
                        kwargs["radiant_fraction"] = 0.21
                    if family == "ElectricRadiator":
                        kwargs["efficiency"] = 0.95
                    if family in ("ElectricRadiantFloor", "RadiantFloor"):
                        kwargs["throttling_range"] = 2.75
                yield family, source_name, explicit, getattr(h, family)(name, **kwargs)


def generate(repo, upstream, output):
    from epsimple.core import GreenRetrofitModel
    from idragon.dragon import hvac

    path = "src/idragon/dragon/hvac.py"
    inventory = json.loads((repo / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repo / "upstream/main.lock.json").read_bytes())
    pin = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    source_hash = "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()
    if (pin != lock["commit"] or pin != inventory["upstream_commit"] or Path(hvac.__file__).resolve() != upstream / path
            or source_hash != next(f["content_hash"] for f in inventory["files"] if f["path"] == path)):
        raise ValueError("Expected the locked IDragon HVAC module.")
    grm = "fixtures/simple-dragon/0.8.2/grm/ASHRAE 140 modified.grm"
    zone = GreenRetrofitModel.from_grjson(str(repo / grm)).to_dragon().zone[0]
    targets = set()
    observed = []
    catalog = []
    for family, source_name, explicit, item in products(hvac):
        catalog.append(item)
        fields = ("fan_efficiency", "fan_pressure", "motor_efficiency", "capacity", "efficiency", "radiant_fraction", "throttling_range")
        state = {key: getattr(item, key) for key in fields if hasattr(item, key)}
        state.update(name=item.name, source=item.source.name if item.source is not None else None)
        outputs, _ = item.to_idf_object(zone, for_heating=item.heatable, for_cooling=item.coolable)
        main = next(obj for obj in outputs if obj.idd.name == item.idf_objtypename and next(iter(obj.data.values())) == item.idf_get_objname(zone))
        names = {"idf_get_objname": item.idf_get_objname(zone)}
        if source_name and family != "DXIndoorUnit":
            names["idf_get_demandbranchname"] = item.idf_get_demandbranchname(zone)
        if family in ("DXIndoorUnit", "FanCoilUnit"):
            for prop in ("idf_get_airinletnodename", "idf_get_airoutletnodename"):
                actual = getattr(item, prop)(zone)
                if actual not in main.data.values():
                    raise ValueError(f"Air node absent in {family}: {actual}")
                names[prop] = actual
        targets.update("SupplySystem." + field for field in names)
        members = {family, family + ".__init__", family + ".heatable", family + ".coolable", family + ".idf_objtypename"}
        if family.startswith("Electric"):
            members.add(family + ".source")
        floor = None
        if family.endswith("RadiantFloor"):
            floor = {"get_target_surfaces": [s.name for s in item.get_target_surfaces(zone)],
                     "idf_get_upperlayername": item.idf_get_upperlayername(zone), "idf_get_lowerlayername": item.idf_get_lowerlayername(zone)}
            members.update(family + "." + field for field in floor)
        clone = None
        if family == "DXIndoorUnit":
            memo = {}
            obj = copy.deepcopy(item, memo)
            clone = {"name": obj.name, "new_instance": obj is not item, "same_source": obj.source is item.source,
                     "memo_reuses_clone": copy.deepcopy(item, memo) is obj, "fan_efficiency": obj.fan_efficiency,
                     "fan_pressure": obj.fan_pressure, "motor_efficiency": obj.motor_efficiency}
            members.add(family + ".__deepcopy__")
        targets.update(members)
        observed.append({"class":family, "source":source_name, "explicit":explicit, "state":state,
                         "heatable":item.heatable, "coolable":item.coolable, "idf_objtypename":item.idf_objtypename,
                         "names":names,"floor":floor,"copy":clone})
    groups = []
    basic = [p for p in catalog if p.name.endswith("basic")]
    sets = [basic, list(reversed(basic)), [basic[0]], [next(s for s in basic if s.source is None)],
            [next(s for s in basic if isinstance(s, hvac.FanCoilUnit) and s.coolable)],
            [s for s in catalog if s.source is not None and s.source.name == "Boiler"]]
    for items in sets:
        group = hvac.SupplyGroup(items)
        groups.append({"input": [s.name for s in items], "heating_systems": [s.name for s in group.heating_systems],
                       "cooling_systems": [s.name for s in group.cooling_systems], "heatable":group.heatable, "coolable":group.coolable,
                       "sources":[s.name for s in group.sources],"availabilities":[s.name if s else None for s in group.availabilities]})
    for member in ("SupplyGroup","SupplyGroup.__init__","SupplyGroup.heating_systems","SupplyGroup.cooling_systems",
                   "SupplyGroup.heatable","SupplyGroup.coolable","SupplyGroup.sources","SupplySystem","SupplySystem.idf_objtypename"):
        targets.add(member)
    bad = {}
    for key, call in {"empty": lambda: hvac.SupplyGroup([]), "availability_length":lambda: hvac.SupplyGroup([basic[0]], availabilities=[]),
                      "repeated_terminal":lambda: hvac.SupplyGroup([basic[0],basic[0]])}.items():
        try: obj = call()
        except (TypeError,ValueError) as err: bad[key] = type(err).__name__
        else: bad[key] = [s.name for s in obj.systems]
    areas = [0.5, 1, 1.5, 997]
    floors = [SimpleNamespace(name=f"Floor {i}",area=v) for i,v in enumerate(areas)]
    threshold_zone = SimpleNamespace(floor_surface=floors,floor_area=sum(areas))
    floor_boundary = {"areas":areas, "target_names":{type(s).__name__: [surface.name for surface in s.get_target_surfaces(threshold_zone)]
                     for s in basic if type(s) in (hvac.RadiantFloor,hvac.ElectricRadiantFloor)}}
    boiler = hvac.Boiler("Same source", hvac.Fuel.NATURALGAS, 0.9)
    other = hvac.Boiler("Same source", hvac.Fuel.NATURALGAS, 0.9)
    duplicate_source_names = [s.name for s in hvac.SupplyGroup([hvac.FanCoilUnit("A",boiler),hvac.FanCoilUnit("B",other)]).sources]
    hp = hvac.HeatPump("Boundary",hvac.Fuel.ELECTRICITY,3,3)
    negative_inputs = [hvac.DXIndoorUnit("negative",hp,fan_pressure=-1),hvac.FanCoilUnit("negative",boiler,fan_pressure=-1),
        hvac.Radiator("negative",-1,boiler),hvac.ElectricRadiator("negative",-1),
        hvac.RadiantFloor("negative",boiler,throttling_range=-1),hvac.ElectricRadiantFloor("negative",throttling_range=-1)]
    negatives = {type(s).__name__: next(getattr(s,k) for k in ("fan_pressure","capacity","throttling_range") if hasattr(s,k)) for s in negative_inputs}
    symbols={v["symbol"]:v["symbol_hash"] for v in inventory["symbols"] if v["path"]==path and v["symbol"] in targets}
    if set(symbols)!=targets: raise ValueError("Current public terminal declarations changed.")
    result={"schema":"dragons.python-reference.main-hvac-terminals.v1","upstream_commit":pin,"source":path,"source_sha256":source_hash,
            "grm":grm,"grm_sha256":hashlib.sha256((repo/grm).read_bytes()).hexdigest(),"zone":zone.name,
            "symbols":symbols,"products":observed,"groups":groups,"group_boundaries":bad,"floor_boundary":floor_boundary,
            "distinct_sources_same_name":duplicate_source_names,"negative_inputs":negatives}
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps(result,indent=2,ensure_ascii=False,allow_nan=False)+"\n",encoding="utf-8",newline="\n")


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--repository-root",type=Path,required=True)
    p.add_argument("--upstream-root",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    a=p.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise SystemExit("Run the locked CPython environment.")
    generate(a.repository_root.resolve(),a.upstream_root.resolve(),a.output.resolve())
