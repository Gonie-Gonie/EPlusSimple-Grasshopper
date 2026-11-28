"""Observe current zone-side HVAC, ventilation, solar and wind resource readers."""

import argparse
import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path
from types import SimpleNamespace


def supply_cases(tag, sources):
    if tag.startswith("electric_"):
        cases = [("standalone", {}), ("second-product", {"description": "Independent electric terminal"})]
    else:
        cases = [(source, {"source_system_id": row["id"]}) for source, row in sources.items()]
        cases += [("missing", {}), ("unknown", {"source_system_id": "missing-source"})]
    if tag in ("electric_radiator", "radiator"):
        fields = {} if tag == "electric_radiator" else {"source_system_id": sources["steam_boiler"]["id"]}
        cases += [(f"capacity-{i}", {**fields, "capacity_heating": value})
                  for i, value in enumerate((None, 0, -1.25, 0.5, 4200.75))]
    return cases


def changed_fields(base, name, values):
    return [(f"{name}-{i}", {**base, name: value}) for i, value in enumerate(values)]


def generate(repository, upstream, output):
    from epsimple.core import hvac

    path = "src/epsimple/core/hvac.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    commit = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    source_hash = "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()
    entry = next(row for row in inventory["files"] if row["path"] == path)
    if (Path(hvac.__file__).resolve() != upstream / path or source_hash != entry["content_hash"]
            or commit != inventory["upstream_commit"] or commit != lock["commit"]):
        raise ValueError("Expected the locked Python HVAC source and inventory.")
    hashes = {row["symbol"]: row["symbol_hash"] for row in inventory["symbols"] if row["path"] == path}
    source_fields = {
        "heatpump": {"fuel_type": "electricity"}, "boiler": {"fuel_type": "natural_gas"},
        "chiller": {"compressor_type": "turbo", "coolingtower_type": "open", "coolingtower_control": "single-speed"},
        "absorption_chiller": {"fuel_type": "oil"}, "steam_boiler": {"fuel_type": "natural_gas"},
        "district_heating": {}, "district_cooling": {},
    }
    sources = {tag: {"name": tag, "id": "SRCE-resource-" + tag, **fields} for tag, fields in source_fields.items()}
    graph = {row["id"]: hvac.SourceSystem.TYPE_MAPPER[tag].from_json(SimpleNamespace(**row))
             for tag, row in sources.items()}
    groups = []
    for tag, cls in hvac.SupplySystem.TYPE_MAPPER.items():
        fields = ["ID", "source", "heatable", "coolable"]
        if tag in ("radiator", "electric_radiator"):
            fields.append("capacity")
        groups.append(("supply_systems", tag, cls, fields, supply_cases(tag, sources)))

    vent = {"airflow_rate": 0.3125, "efficiency_heating": 0.875, "efficiency_cooling": 0.625}
    vent_cases = [("defaults", {}), ("explicit", vent)]
    for key in vent:
        vent_cases.extend(changed_fields(vent, key, (None, -0.5, 0, 0.25, 1, 1.5)))
    groups.append(("ventilation_systems", "energy_recovery_ventilator", hvac.VentilationSystem,
                   ["ID", "airflow_rate", "heating_efficiency", "cooling_efficiency"], vent_cases))

    pv = {"area": 1.25, "efficiency": 0.125, "azimuth": -12.5, "tilt": 37.5}
    pv_cases = [("explicit", pv)]
    for key, values in {"area": (-1, 0, 100), "efficiency": (-0.5, 0, 1, 1.25),
                        "azimuth": (-360, -359.5, 0, 359.5, 360), "tilt": (-1, 0, 90, 91)}.items():
        pv_cases.extend(changed_fields(pv, key, values))
        pv_cases.append(("missing-" + key, {k: v for k, v in pv.items() if k != key}))
    groups.append(("renewable_energy_systems", "photovoltaic_panel", hvac.PhotoVoltaicSystem,
                   ["ID", "area", "efficiency", "azimuth", "tilt"], pv_cases))

    wind = {"capacity": 4000.25, "type": "vertical"}
    wind_cases = [("explicit", wind), ("missing-capacity", {"type": "horizontal"}), ("missing-type", {"capacity": 1500})]
    wind_cases += changed_fields(wind, "capacity", (False, True, None, -5, 0, 0.125, 5000))
    wind_cases += changed_fields(wind, "type", ("horizontal", "vertical", "unknown", "Vertical", None))
    groups.append(("renewable_energy_systems", "wind_turbine", hvac.WindTurbineSystem, ["ID", "capacity", "type"], wind_cases))

    observed = []
    for group, tag, cls, fields, cases in groups:
        rows = []
        for label, values in cases:
            data = {"id": f"resource-{tag}-{label}", "name": f"Resource {tag} {label}", **values}
            args = (SimpleNamespace(**data), graph) if group == "supply_systems" else (SimpleNamespace(**data),)
            try:
                item = cls.from_json(*args)
            except (AttributeError, KeyError, TypeError, ValueError) as error:
                rows.append({"case": label, "input": data, "accepted": False, "error": type(error).__name__})
                continue
            state = {"name": item.name}
            for field in fields:
                if field == "source":
                    external = item.source
                    if isinstance(external, hvac.NoneSource):
                        if external is not hvac.NoneSource() or external.to_dragon() is not None:
                            raise ValueError("Unexpected electric supply sentinel.")
                        state[field] = None
                    else:
                        if external is not graph[external.ID]:
                            raise ValueError("The resolved source lost its catalog identity.")
                        state[field] = external.ID
                else:
                    state[field] = getattr(item, field)
            rows.append({"case": label, "input": data, "accepted": True, "state": state})
        members = ["from_json", *fields]
        symbols = {cls.__name__ + "." + field: hashes[cls.__name__ + "." + field] for field in members
                   if cls.__name__ + "." + field in hashes}
        observed.append({"group": group, "tag": tag, "class": cls.__name__, "fields": fields, "symbols": symbols, "cases": rows})
    result = {"schema": "dragons.python-reference.main-hvac-resources.v1", "upstream_commit": commit,
              "source": path, "source_sha256": source_hash, "source_resources": sources, "groups": observed,
              "base_symbols": {k: hashes[k] for k in ("SupplySystem.heatable", "SupplySystem.coolable")}}
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False) + "\n",
                      encoding="utf-8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise SystemExit("CPython 3.12.7 and PYTHONHASHSEED=0 are required.")
    generate(args.repository_root.resolve(), args.upstream_root.resolve(), args.output.resolve())
