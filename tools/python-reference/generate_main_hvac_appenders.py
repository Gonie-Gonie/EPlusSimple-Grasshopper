"""Observe IDF topology and individual mutable Python HVAC postprocessor operations."""

import argparse
import hashlib
import importlib.util
import json
import os
import subprocess
import struct
import sys
from pathlib import Path

TYPES = ("BranchList", "Connector:Splitter", "Connector:Mixer", "ZoneHVAC:EquipmentList",
         "NodeList", "ZoneHVAC:EquipmentConnections", "ZoneTerminalUnitList", "Schedule:Compact")
FAMILIES = {
    "DemandBranchAppender": ("demand_branch", TYPES[:3]),
    "EquipmentListAppender": ("equipment_list", (TYPES[3],)),
    "SequentialLoadFractionController": ("sequential_controller", (TYPES[3],TYPES[7])),
    "SupplySystemToIdfPostProcessor": ("postprocessor", TYPES),
    "ZoneAirNodeAppender": ("zone_air_node", (TYPES[4],TYPES[5])),
    "ZoneTerminalUnitAppender": ("zone_terminal_unit", (TYPES[6],)),
}

def probes_by_symbol(name, probes):
    """Keep each low-level observation tied to the declaration it actually called."""
    if name == "DemandBranchAppender":
        standalone = probes["standalone_methods"]["state"]
        counts = probes["count_probes"]
        return {name:probes["run_and_rerun"],
            "count_current_branches_branchlist":counts["branchlist_two_nonnull"],
            "count_current_branches_connector":{k:v for k,v in counts.items() if k.startswith("connector_")},
            "append_to_branchlist":standalone["BranchList"],"append_to_mixer":standalone["Connector:Mixer"],
            "append_to_spliter":standalone["Connector:Splitter"],
            "run":{k:probes[k] for k in ("run_and_rerun","failure_prefix_missing_mixer")}}
    if name == "EquipmentListAppender":
        return {name:probes["run_and_rerun"],"count_current_equipments":probes["count_probes"],
                "run":{k:probes[k] for k in ("run_and_rerun","missing_equipment_list","run_first_hole_overwrites_slot")}}
    if name == "SequentialLoadFractionController":
        return {name:probes["multi_active"],"find_target_equipment_number":probes["find_target"],
                "run":{k:probes[k] for k in ("one_active","zero_active","multi_active","partial_failure_after_schedule_append")}}
    if name == "SupplySystemToIdfPostProcessor":
        probe = probes["probe"]
        return {name:probes["direct_instantiation"],
            "__init__":{k:probe[k] for k in ("supply_alias_preserved","zone_alias_preserved")},
            "source":{k:probe[k] for k in ("source_identity_before_mutation","source_dynamic_after_supply_mutation")},
            "run":{"abstract_run_body":probes["abstract_run_body"],"argument_alias":probe["run_argument_identity_preserved"]}}
    if name == "ZoneAirNodeAppender":
        return {name:probes["existing_lists"],"count_current_nodes":probes["count_probes"],
            "ensure_nodelist_existence":{k:probes[k] for k in ("existing_lists","missing_connection_failure_prefix")},
            "run":probes["missing_lists_run_and_rerun"]}
    if name == "ZoneTerminalUnitAppender":
        return {name:probes["run_and_rerun"],"count_current_units":probes["count_probes"],
            "run":{k:probes[k] for k in ("run_and_rerun","missing_list")}}
    raise ValueError(name)


def schedule_value(value):
    try:
        return "f64:" + struct.pack(">d",float(value)).hex()
    except (ValueError,TypeError):
        return "" if value is None else str(value)


def expanded_schedule_fields(fields, compare):
    profile = compare.parse_schedule_compact_profile(fields)
    expanded = fields[:2]
    for (month,day), days in profile:
        expanded.append(f"Through: {month}/{day}")
        by_day = dict(days)
        labels = ["Monday","Tuesday","Wednesday","Thursday","Friday","Saturday","Sunday",
                  "Holiday SummerDesignDay WinterDesignDay CustomDay1 CustomDay2"]
        for label in labels:
            day_names = label.lower().split()
            interpolation, intervals = by_day[day_names[0]]
            if interpolation != "no" or any(by_day[d]!=(interpolation,intervals) for d in day_names):
                raise ValueError("The five special-day profiles can no longer be grouped without changing a fraction.")
            expanded.append("For: "+label)
            for minute,value in intervals:
                expanded.extend((f"Until: {minute//60:02d}:{minute%60:02d}",repr(value)))
    if compare.parse_schedule_compact_profile(expanded) != profile:
        raise ValueError("Expanding a grouped For selector changed the underlying schedule.")
    return [schedule_value(value) for value in expanded]


def generate(repo, upstream, output):
    from epsimple.core import GreenRetrofitModel
    from idragon.dragon import hvac
    sys.path.insert(0,str(repo/"tools/compatibility-runner"))
    import compare_outputs

    inventory = json.loads((repo/"upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repo/"upstream/main.lock.json").read_bytes())
    pin = subprocess.check_output(["git","-C",upstream,"rev-parse","HEAD"],text=True).strip()
    path = "src/idragon/dragon/hvac.py"
    sha = "sha256:" + hashlib.sha256((upstream/path).read_bytes()).hexdigest()
    if (pin != lock["commit"] or pin != inventory["upstream_commit"] or Path(hvac.__file__).resolve()!=upstream/path
            or sha!=next(v["content_hash"] for v in inventory["files"] if v["path"]==path)):
        raise ValueError("The loaded postprocessor source does not match its pinned inventory entry.")
    scaffold_path = Path(__file__).with_name("generate_dragon_hvac_appenders_controllers_oracle.py")
    spec = importlib.util.spec_from_file_location("main_hvac_appender_scaffold", scaffold_path)
    scaffold = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(scaffold)
    families = []
    for cls,(observer,types) in FAMILIES.items():
        dictionary = getattr(scaffold,"_observe_"+observer)(hvac)
        if cls in ("EquipmentListAppender","SequentialLoadFractionController"):
            zone = scaffold._ZoneStub("Capacity")
            for count in (998,999):
                equipment = scaffold._equipment_list(zone,[f"Unit {idx}" for idx in range(1,count+1)])
                if cls == "EquipmentListAppender":
                    dictionary["count_probes"][f"groups_{count}"] = hvac.EquipmentListAppender.count_current_equipments(equipment)
                else:
                    find = hvac.SequentialLoadFractionController.find_target_equipment_number
                    dictionary["find_target"][f"last_of_{count}"] = find(equipment,f"Unit {count}")
                    dictionary["find_target"][f"missing_from_{count}"] = scaffold._attempt(lambda:find(equipment,"Absent"))
        per_member = {cls if key==cls else cls+"."+key:value for key,value in probes_by_symbol(cls,dictionary).items()}
        owned = {v["symbol"]:v["symbol_hash"] for v in inventory["symbols"]
                 if v["path"]==path and v["symbol"].split(".")[0]==cls}
        if per_member.keys() != owned.keys():
            raise ValueError(f"Postprocessor source declarations changed: {cls}")
        families.append({"class":cls,"types":types,"symbols":owned,"python_postprocessor":per_member})
    examples = []
    for filename in ("boiler-heating-fuel-shared-matrix.grm","district-shared-fcu-radiator-radiant-dhw.grm",
                     "dx-erv-pv-openings.grm","two-zone-one-sided-adjacency-shared-hp.grm"):
        rel = "fixtures/compatibility/0.8.1/" + filename
        grm = repo / rel
        model = GreenRetrofitModel.from_grjson(str(grm))
        idf = model.to_idf("use")
        objects = {}
        for kind in TYPES:
            rows = []
            for obj in idf[kind]:
                if kind=="Schedule:Compact" and "_fraction_for_" not in obj["Name"]:
                    continue
                fields = ["" if val is None else str(val) for val in obj.values()]
                while fields and not fields[-1]:
                    fields.pop()
                if kind=="Schedule:Compact":
                    fields=expanded_schedule_fields(fields,compare_outputs)
                if kind in TYPES[:3] and " Demand " not in fields[0]:
                    continue
                rows.append(fields)
            objects[kind] = sorted(rows, key=lambda fields:fields[0])
        examples.append({"grm":rel,"sha256":hashlib.sha256(grm.read_bytes()).hexdigest(),"objects":objects})
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps({"schema":"dragons.python-reference.hvac-appender-runtime.v1","upstream_commit":pin,
        "source":path,"source_sha256":sha,"families":families,"examples":examples},
        ensure_ascii=False,sort_keys=True,indent=2,allow_nan=False)+"\n",encoding="utf-8",newline="\n")


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--repository-root",type=Path,required=True)
    p.add_argument("--upstream-root",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    a=p.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0": raise SystemExit("Run the pinned Python oracle.")
    generate(a.repository_root.resolve(),a.upstream_root.resolve(),a.output.resolve())
