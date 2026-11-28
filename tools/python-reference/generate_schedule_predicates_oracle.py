"""Generate bounded DaySchedule, RuleSet, and Schedule predicate observations."""
from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys

_PREDICATES = (
    "__and__", "__ge__", "__gt__", "__invert__", "__le__", "__lt__", "__or__",
    "element_eq", "element_ne", "is_between", "is_negative", "is_nonzero", "is_off",
    "is_on", "is_positive", "is_zero",
)

def generate(repository: Path, upstream: Path, output: Path) -> None:
    from idragon.dragon import profile

    source_path = "src/idragon/dragon/profile.py"
    source = (upstream / source_path).resolve()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    checkout_commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    source_hash = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    entry = next(item for item in inventory["files"] if item["path"] == source_path)
    if (Path(profile.__file__).resolve() != source or source_hash != entry["content_hash"]
            or lock["commit"] != inventory["upstream_commit"] or checkout_commit != lock["commit"]):
        raise ValueError("The imported profile module does not match the current inventory.")
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"] if item["path"] == source_path}
    families = []
    for name, generator, targets, expected_count, types in (
        ("DaySchedule", "day_schedule", _PREDICATES, 82, (profile.DaySchedule,)),
        ("RuleSet", "rule_set", _PREDICATES, 82, (profile.DaySchedule, profile.RuleSet)),
        ("Schedule", "schedule", (*_PREDICATES, "element_min", "element_max"), 92,
         (profile.DaySchedule, profile.RuleSet, profile.Schedule)),
    ):
        # These modules define the reviewed input cases and executable observers.
        # All schedule objects used by execute_case belong to the current pin.
        suite = runpy.run_path(str(repository / "tools/python-reference" / f"generate_{generator}_operations_oracle.py"))
        groups = {f"{name}.{target}": [] for target in targets}
        for case in suite["case_definitions"]():
            symbol = case["symbol"]
            if symbol in groups:
                observed = suite["execute_case"](case, *types, profile.ScheduleType)
                if observed["symbol"] != symbol or "expected_dotnet" in observed:
                    raise ValueError(f"Predicate needs a separate adaptation review: {symbol} ({case['id']})")
                groups[symbol].append(observed)
        case_ids = [case["id"] for cases in groups.values() for case in cases]
        if not all(groups.values()) or len(case_ids) != expected_count or len(set(case_ids)) != expected_count:
            raise ValueError(f"Unexpected {name} case inventory.")
        families.append({
            "name": name,
            "symbols": [{"name": symbol, "upstream_sha256": symbols[symbol], "cases": groups[symbol]}
                        for symbol in sorted(groups)],
        })
    data = {
        "schema": "dragons.python-reference.schedule-predicates.v1",
        "upstream_commit": lock["commit"], "source": source_path, "source_sha256": source_hash,
        "families": families,
    }
    encoded = json.dumps(data, allow_nan=False, ensure_ascii=False, separators=(",", ":"), sort_keys=True).encode("utf-8")
    with output.open("wb") as stream:
        with gzip.GzipFile(filename="", fileobj=stream, mode="wb", compresslevel=9, mtime=0) as archive:
            archive.write(encoded)

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Run the generator with pinned CPython 3.12.7 and PYTHONHASHSEED=0.")
    generate(args.repository_root, args.upstream_root, args.output)
