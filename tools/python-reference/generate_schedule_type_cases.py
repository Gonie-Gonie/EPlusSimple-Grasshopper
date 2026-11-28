"""Generate type-limit objects, enum metadata and validation observations on the active pin."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys


def generate(repository: Path, upstream: Path, output: Path) -> None:
    from idragon.dragon import profile

    source_path = "src/idragon/dragon/profile.py"
    source = (upstream / source_path).resolve()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    current = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    digest = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    if (current != inventory["upstream_commit"] or current != lock["commit"] or Path(profile.__file__).resolve() != source
            or digest != next(f["content_hash"] for f in inventory["files"] if f["path"] == source_path)):
        raise ValueError("Unexpected Python profile version.")
    suite = runpy.run_path(str(repository / "tools/python-reference/generate_schedule_type_oracle.py"))
    suite["validate_case_specs"]()
    types = []
    for member in profile.ScheduleType:
        record = member.to_idf_object()
        fields = list(record.data.values())
        validations = [
            {"id": spec["id"], "input": spec["input"], "outcome": suite["observe_validation"](member, spec)}
            for spec in sorted(suite["VALIDATION_CASE_SPECS"][member.value], key=lambda s: s["id"])
        ]
        types.append({"type": member.value, "enum_name": member.name, "idf_objname": member.idf_objname,
                      "numeric_type": member.numeric_type, "unit_type": member.unit_type,
                      "lower_limit": member.lower_limit, "upper_limit": member.upper_limit,
                      "idf_object": {"fields": fields, "object_type": record.idd.name}, "validation_cases": validations})
    names = {"ScheduleType", *("ScheduleType." + member.name for member in profile.ScheduleType),
             *("ScheduleType." + name for name in ("idf_objname", "numeric_type", "unit_type", "lower_limit",
                                                  "upper_limit", "to_idf_object", "validate"))}
    symbols = {row["symbol"]: row["symbol_hash"] for row in inventory["symbols"]
               if row["path"] == source_path and row["symbol"] in names}
    if len(symbols) != 12 or [t["type"] for t in types] != list(suite["TYPE_ORDER"]):
        raise ValueError("The reviewed schedule type domain has changed.")
    result = {"schema": "dragons.python-reference.current-schedule-types.v1",
              "source": source_path, "source_sha256": digest, "upstream_commit": current, "symbols": symbols, "types": types}
    output.write_text(json.dumps(result, allow_nan=False, ensure_ascii=False, sort_keys=True, indent=2)
                      + "\n", encoding="utf8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
