"""Observe terminal/group IDF output and repeated floor-construction postprocessor calls."""

import argparse
import hashlib
import importlib.util
import json
import os
import subprocess
import sys
from pathlib import Path
from types import SimpleNamespace


def records(objects):
    result = []
    for obj in objects:
        values = list(obj.data.values())
        while values and values[-1] in (None, ""):
            values.pop()
        result.append({"type": obj.idd.name, "fields": ["" if v is None else v for v in values]})
    return result


def terminal_result(objects, processors, group, model):
    zone = model.zone[0]
    members = group.systems
    literal = records(objects)
    result = {"objects": literal, "processors": [type(p).__name__ for p in processors]}
    zone.supply = group
    try:
        completed = model.to_idf("use")
    except AttributeError as exc:
        if ("'Schedule' object has no attribute 'changetype'" != str(exc)
                or sum(s.heatable for s in members) != 1 or sum(s.coolable for s in members) != 1
                or not any(schedule is not None for schedule in group.availabilities)):
            raise
        # With a single participant in either mode the controller assigns fraction one.
        # Observe this assignment in the otherwise identical group with implicit availability.
        result["explicit_availability_controller_error"] = str(exc)
        zone.supply = type(group)(members)
        try:
            completed = model.to_idf("use")
        finally:
            zone.supply = group
    named = {("ZoneHVAC:EquipmentList", zone.idf_equipmentlistname)}
    for processor in processors:
        family = type(processor).__name__
        if family == "DemandBranchAppender":
            src = processor.source
            named.update((("BranchList", src.idf_demandbranchlistname),
                          ("Connector:Mixer", src.idf_demandmixername),
                          ("Connector:Splitter", src.idf_demandsplittername)))
        elif family == "ZoneAirNodeAppender":
            named.update((("NodeList", zone.idf_airexhaustnodelistname),
                          ("NodeList", zone.idf_airinletnodelistname)))
        elif family == "ZoneTerminalUnitAppender":
            named.add(("ZoneTerminalUnitList", processor.source.idf_terminalunitlistname))
        elif family == "RadiantFloorConstructionAppender":
            for surface in processor.supply.get_target_surfaces(zone):
                named.add(("Construction", surface.construction.name + ":for:" + surface.name))
                if surface.adjacent is not None:
                    other = surface.adjacent
                    named.add(("Construction", other.construction.name + ":for:" + other.name))
        elif family not in ("SequentialLoadFractionController", "EquipmentListAppender"):
            raise ValueError("Unobserved terminal processor " + family)
    topology = []
    for kind, name in sorted(named):
        matches = [o for o in completed[kind] if next(iter(o.data.values())) == name]
        if len(matches) != 1:
            raise ValueError(f"Expected one {kind} named {name}, found {len(matches)}")
        topology.extend(records(matches))
    result["assembled_topology"] = topology
    positive = {
        item.idf_get_objname(zone)
        for item in members
        if type(item).__name__ in ("Radiator", "ElectricRadiator") and item.radiant_fraction > 0
    }
    if not positive:
        return result

    # Retain the unmodified upstream output. Build the EnergyPlus receiver fields from
    # independently observed zone geometry for exactly the positive radiant baseboards.
    total_area = sum(surface.area for surface in zone.surface)
    pairs = [value for surface in zone.surface for value in (surface.name, surface.area / total_area)]
    corrected = []
    for row in literal:
        kind, fields = row["type"], list(row["fields"])
        if fields[0] in positive:
            if kind.endswith(":Electric"):
                assert len(fields) == 8
                fields.append(0)
            else:
                assert (kind.endswith(":Water") and len(fields) == 9) or (kind.endswith(":Steam") and len(fields) == 8)
            fields.extend(pairs)
        elif kind.endswith(":Water:Design") and fields[0].removeprefix("DesignOf_") in positive:
            assert len(fields) == 6
            fields.append(0)
        corrected.append({"type": kind, "fields": fields})
    result["positive_radiant_receiver_objects"] = corrected
    return result


def floor_boundaries(hvac):
    from idragon import IDF
    result = []
    reverse = SimpleNamespace(name="Opposite", construction=SimpleNamespace(name="Slab"))
    floor = SimpleNamespace(name="Direct", construction=SimpleNamespace(name="Slab"), adjacent=reverse, area=20)
    zone = SimpleNamespace(name="Layers", floor_area=20, floor_surface=[floor])
    boiler = hvac.Boiler("Boiler", hvac.Fuel.NATURALGAS, 0.9)
    for item in (hvac.RadiantFloor("Panels", boiler), hvac.ElectricRadiantFloor("Panels")):
        appender = hvac.RadiantFloorConstructionAppender(item,zone)
        for label, material, opposite in [
            ("layered", ["L1","L2"], ["R1","R2"]), ("sparse", ["L1",None,"L3"], ["R1",None,"R3"]),
            ("missing",None, None), ("direct-limit", [f"L{i}" for i in range(1,10)], ["R1"]),
            ("adjacent-limit",None,[f"R{i}" for i in range(1,10)]),
        ]:
            doc = IDF(ensure_validity=False,create_required=False)
            inputs = [["Other","Unchanged"]]
            if material is not None: inputs.append(["Slab:for:Direct",*material])
            if opposite is not None: inputs.append(["Slab:for:Opposite",*opposite])
            for inp in inputs: doc.append(hvac.IdfObject("Construction",inp,ignore_default=True))
            runs = []
            for _ in range(2):
                try: appender.run(doc)
                except (IndexError, KeyError, ValueError, TypeError) as exc: error=type(exc).__name__
                else:error=None
                runs.append({"error":error,"objects":records(doc["Construction"])})
            result.append({"class":type(item).__name__, "case":label,"input":inputs,"runs":runs})
    return result


def generate(repo,upstream,out):
    from epsimple.core import GreenRetrofitModel
    from idragon.dragon import hvac
    from idragon.dragon.profile import Schedule, ScheduleType
    path="src/idragon/dragon/hvac.py"
    inv=json.loads((repo/"upstream/main/public-symbol-inventory.json").read_bytes())
    lock=json.loads((repo/"upstream/main.lock.json").read_bytes())
    pin=subprocess.check_output(["git","-C",upstream,"rev-parse","HEAD"],text=True).strip()
    h="sha256:"+hashlib.sha256((upstream/path).read_bytes()).hexdigest()
    if (pin!=lock["commit"] or pin!=inv["upstream_commit"] or Path(hvac.__file__).resolve()!=upstream/path or
            h!=next(f["content_hash"] for f in inv["files"] if f["path"]==path)):
        raise ValueError("Unexpected terminal reference source.")
    spec=importlib.util.spec_from_file_location("terminal_inputs",repo/"tools/python-reference/generate_main_hvac_terminals.py")
    inputs=importlib.util.module_from_spec(spec);spec.loader.exec_module(inputs)
    grm="fixtures/simple-dragon/0.8.2/grm/ASHRAE 140 modified.grm"
    model=GreenRetrofitModel.from_grjson(str(repo/grm)).to_dragon()
    zone=model.zone[0]
    zone.profile.hvac_availability=Schedule.from_constant("Terminal availability",1,ScheduleType.ONOFF)
    cases=[];catalog={};targets={"SupplyGroup.to_idf_object","SupplySystem.to_idf_object", "RadiantFloorConstructionAppender",
                                "RadiantFloorConstructionAppender.run","SequentialLoadFractionController.run"}
    for family,source_name,explicit,item in inputs.products(hvac):
        targets.add(family+".to_idf_object")
        catalog[item.name]=item
        objects,processors=item.to_idf_object(zone,for_heating=item.heatable,for_cooling=item.coolable)
        cases.append({"class":family,"source":source_name,"explicit":explicit,"name":item.name,
                      **terminal_result(objects,processors,hvac.SupplyGroup([item]),model)})
    groups=[]
    for index,names in enumerate((["DXIndoorUnit HP basic","FanCoilUnit Boiler basic","ElectricRadiator electric basic"],
                                ["ElectricRadiator electric custom","FanCoilUnit District cool custom"])):
        members=[catalog[name] for name in names]
        avail=[Schedule.from_constant("Explicit terminal off",0,ScheduleType.ONOFF),None] if index==1 else None
        group=hvac.SupplyGroup(members,availabilities=avail)
        objects,processors=group.to_idf_object(zone)
        groups.append({"members":names,"profile_availability_index":0 if index==1 else None,
                       **terminal_result(objects,processors,group,model)})
    hashes={r["symbol"]:r["symbol_hash"] for r in inv["symbols"] if r["path"]==path and r["symbol"] in targets}
    if set(hashes)!=targets:raise ValueError("Missing public emitter")
    payload={"schema":"dragons.python-reference.main-hvac-terminal-emission.v1","upstream_commit":pin,"source":path,"source_sha256":h,
             "symbols":hashes,"grm":grm,"grm_sha256":hashlib.sha256((repo/grm).read_bytes()).hexdigest(),
             "cases":cases,"groups":groups,"radiant_appender":floor_boundaries(hvac)}
    out.parent.mkdir(parents=True,exist_ok=True)
    out.write_text(json.dumps(payload,ensure_ascii=False,sort_keys=True,separators=(",",":"),allow_nan=False)+"\n",encoding="utf8",newline="\n")


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--repository-root",type=Path,required=True)
    p.add_argument("--upstream-root",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    a=p.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":raise SystemExit("Run the locked CPython environment.")
    generate(a.repository_root.resolve(),a.upstream_root.resolve(),a.output.resolve())
