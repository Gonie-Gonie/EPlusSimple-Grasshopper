"""Observe standalone DHW, ERV, photovoltaic and wind authoring with the locked Python module."""

import argparse
import hashlib
import json
import math
import os
import subprocess
import sys
from pathlib import Path


def inputs(hvac):
    base = {"name": "Domestic product", "fuel": "NaturalGas", "efficiency": 0.85}
    yield "DomesticHotWater", base, {"fuel": [member.value for member in hvac.Fuel] + ["unknown"],
                                     "efficiency": [-0.5, 0, 0.000000125, 0.5, 1, 1.01]}
    base = {"name": "Heat recovery", "heating_efficiency": 0.78, "cooling_efficiency": 0.62}
    yield "EnergyRecoveryVentilator", base, {"heating_efficiency": [-0.5, 0, 1, 1.5], "cooling_efficiency": [-0.5, 0, 1, 1.5]}
    base = {"name": "Photovoltaic module", "area": 4, "tilt": 25, "azimuth": 180, "efficiency": 0.18}
    yield "PhotoVoltaicPanel", base, {"area": [-1, 0, 16], "tilt": [-1, 0, 90, 91],
        "azimuth": [-1, 0, 359.5, 360], "efficiency": [-1, 0, 0.000000125, 0.25, 1, 1.01, math.nextafter(0, 1)],
        "effective_area_ratio": [-1, 0, 0.000000125, 0.75, 1, 1.01, math.nextafter(0, 1)]}
    base = {"name": "Roof wind", "capacity": 2000, "type": "horizontal"}
    yield "WindTurbine", base, {"capacity": [-1, 0, 125.25, 5500.75], "type": ["horizontal", "vertical", "unknown"]}


def authored_objects(family, items):
    # These are the six PV objects and their authored IDF fields, including the generator coupling defaults.
    # Wind uses ignore_default=True. Preserve every populated position and every internal blank.
    projected = []
    for obj in items:
        values = list(obj.data.values())
        if family == "PhotoVoltaicPanel":
            count = {"Shading:Site": 8, "PhotovoltaicPerformance:Simple": 4, "Generator:Photovoltaic": 7,
                     "ElectricLoadCenter:Generators": 4, "ElectricLoadCenter:Inverter:Simple": 5,
                     "ElectricLoadCenter:Distribution": 8}[obj.idd.name]
            values = values[:count]
        else:
            while values and values[-1] in (None, ""):
                values.pop()
        fields = []
        for item in values:
            if item in (None, ""):
                fields.append("")
            elif isinstance(item, (int, float)):
                if not math.isfinite(item):
                    raise ValueError("Nonfinite generator output")
                fields.append(item)
            else:
                fields.append(str(item))
        projected.append({"type": obj.idd.name, "fields": fields})
    return projected


def generate(repo, upstream, output):
    from idragon.dragon import hvac

    path = "src/idragon/dragon/hvac.py"
    inventory = json.loads((repo / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repo / "upstream/main.lock.json").read_bytes())
    file = next(row for row in inventory["files"] if row["path"] == path)
    source_hash = "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()
    pin = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    if (Path(hvac.__file__).resolve() != upstream / path or file["content_hash"] != source_hash
            or pin != inventory["upstream_commit"] or pin != lock["commit"]):
        raise ValueError("The loaded HVAC source must match the locked inventory.")
    groups = []
    for family, base, changes in inputs(hvac):
        cls = getattr(hvac, family)
        fields = list(changes)
        members = {family, family + ".__init__", family + ".to_idf_object"}
        members.update(family + "." + k for k in fields if isinstance(getattr(cls, k, None), property))
        if family == "WindTurbine":
            members.add(family + ".__str__")
        symbols = {row["symbol"]: row["symbol_hash"] for row in inventory["symbols"]
                   if row["path"] == path and row["symbol"] in members}
        if set(symbols) != members:
            raise ValueError(f"Missing public symbols for {family}")
        probes = [("base", base)]
        for key, values in changes.items():
            probes.extend((f"{key}-{i}", {**base, key: v}) for i, v in enumerate(values))
        observations = []
        for label, data in probes:
            row = {"case": label, "input": data}
            try:
                obj = cls(**data)
            except (TypeError, ValueError) as err:
                row.update(accepted=False, error=type(err).__name__)
            else:
                row.update(accepted=True, state={k: getattr(obj, k) for k in ["name", *fields]})
                if family == "WindTurbine":
                    row["text"] = str(obj)
                emit = (family in ("DomesticHotWater", "EnergyRecoveryVentilator") or label == "base"
                        or family == "WindTurbine" and label in ("capacity-2", "capacity-3", "type-1")
                        or family == "PhotoVoltaicPanel" and label in ("area-2", "efficiency-3", "effective_area_ratio-3"))
                if emit:
                    row["objects"] = authored_objects(family, obj.to_idf_object())
            observations.append(row)
        groups.append({"class": family, "symbols": symbols, "cases": observations})
    result = {"schema": "dragons.python-reference.main-hvac-generation.v1", "upstream_commit": pin,
              "source": path, "source_sha256": source_hash, "groups": groups}
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise SystemExit("CPython 3.12.7 and PYTHONHASHSEED=0 are required.")
    generate(args.repository_root.resolve(), args.upstream_root.resolve(), args.output.resolve())
