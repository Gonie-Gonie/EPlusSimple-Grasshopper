"""Observe current GRM HVAC vocabulary and concrete IDF emissions from the pinned Python source."""

import argparse
import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path


def generate(repository: Path, upstream: Path, output: Path) -> None:
    from epsimple.core import hvac as simple
    from idragon.dragon import hvac as dragon

    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    head = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    if lock["commit"] != head or inventory["upstream_commit"] != head:
        raise ValueError("The HVAC oracle requires the exact pinned upstream and inventory.")
    groups = []
    for module, path, names in [
        (simple, "src/epsimple/core/hvac.py", ["Fuel", "CompressorType", "CoolingTowerType", "CoolingTowerControl"]),
        (dragon, "src/idragon/dragon/hvac.py", ["Fuel", "CompressorType"]),
    ]:
        source = upstream / path
        source_hash = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
        source_row = next(row for row in inventory["files"] if row["path"] == path)
        if Path(module.__file__).resolve() != source.resolve() or source_hash != source_row["content_hash"]:
            raise ValueError(f"The loaded HVAC source differs from the inventory: {path}")
        symbol_hashes = {row["symbol"]: row["symbol_hash"] for row in inventory["symbols"] if row["path"] == path}
        for name in names:
            family = getattr(module, name)
            members = []
            for item in family:
                member = {"symbol": name + "." + item.name, "token": item.value}
                if str(item) != item.value or family(item.value) is not item:
                    raise ValueError(f"HVAC enum lookup/serialization drifted for {item.name}.")
                if module is dragon and name == "Fuel":
                    boiler = dragon.Boiler("Trial", item, 0.85)
                    primary = next(obj for obj in boiler.to_idf_object() if obj.get("Name") == boiler.idf_objname)
                    member["idf_fuel"] = primary["Fuel Type"]
                elif module is dragon and name == "CompressorType":
                    tower = dragon.OpenSingleSpeedCoolingTower("Tower", 24000)
                    chiller = dragon.Chiller("Trial", 3.0, 18000, item, tower)
                    curve = item.to_idf_curve_object(chiller)[0]
                    member["curve_name"] = curve["Name"]
                    member["curve_constant"] = float(curve["Coefficient1 Constant"])
                member["hash"] = symbol_hashes[member["symbol"]]
                members.append(member)
            groups.append({"source": path, "source_sha256": source_hash, "name": name,
                           "hash": symbol_hashes[name], "members": members})
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps({"schema":"dragons.python-reference.main-hvac-enums.v1",
        "upstream_commit":head, "groups":groups}, ensure_ascii=False, indent=2, allow_nan=False) + "\n",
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
