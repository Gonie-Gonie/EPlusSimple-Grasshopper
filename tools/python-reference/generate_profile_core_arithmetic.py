"""Evaluate the profile core and arithmetic case designs against the active Python pin."""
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

SOURCE = "src/idragon/dragon/profile.py"
OPERATION_MEMBERS = frozenset((
    "__add__", "__mul__", "__radd__", "__rmul__", "__rsub__", "__rtruediv__", "__sub__", "__truediv__",
    "normalize_by_max", "where",
))


def generate(repository: Path, upstream: Path, output: Path) -> None:
    from idragon.dragon import profile

    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    source = (upstream / SOURCE).resolve()
    source_hash = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    actual_commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    if (actual_commit != lock["commit"] or inventory["upstream_commit"] != actual_commit
            or source != Path(profile.__file__).resolve()
            or source_hash != next(item["content_hash"] for item in inventory["files"] if item["path"] == SOURCE)):
        raise ValueError("The current Python profile module must match the locked source inventory.")
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"] if item["path"] == SOURCE}
    day, rule, year, shape = profile.DaySchedule, profile.RuleSet, profile.Schedule, profile.ScheduleType
    suites = (
        ("day_schedule_core", (day, shape), 14),
        ("rule_set_core", (rule, day, shape), 24),
        ("profile_residual", (profile.Profile, year, rule, day, shape, profile.ScheduleOperationError), 5),
        ("schedule_core", (day, rule, year, shape), 22),
        ("day_schedule_operations", (day, shape), 12),
        ("rule_set_operations", (day, rule, shape), 12),
        ("schedule_operations", (day, rule, year, shape), 10),
    )
    groups = []
    for label, classes, expected in suites:
        suite = runpy.run_path(str(repository / "tools/python-reference" / f"generate_{label}_oracle.py"))
        # Some source-pinned native scenario routines assert literal expected outputs. Require
        # independent current Python execution to reproduce each reviewed case before reusing them.
        previous_fixture = repository / "fixtures/reference/python-0.7.0" / (label.replace("_", "-") + "-oracle.json")
        reviewed = {case["id"]: case for case in json.loads(previous_fixture.read_bytes())["cases"]}
        cases = {}
        ids = set()
        for case in suite["case_definitions"]():
            symbol = case["symbol"]
            if label.endswith("_operations"):
                member = symbol.split(".")[-1]
                if member not in OPERATION_MEMBERS and not (label != "schedule_operations" and member in ("element_min", "element_max")):
                    continue
            if label.endswith("_operations") or label == "schedule_core":
                observation = suite["execute_case"](case, *classes)
            else:
                observation = {
                    "executor": case["executor"], "id": case["id"], "symbol": symbol,
                    "python": suite["_execute"](case["id"], *classes),
                }
                if case["expected_dotnet"] is not None:
                    observation["expected_dotnet"] = case["expected_dotnet"]
            if symbol not in symbols or observation["id"] in ids or observation["symbol"] != symbol:
                raise ValueError(f"Invalid case for {label}: {symbol} ({case['id']})")
            if observation != reviewed.get(observation["id"]):
                raise ValueError(f"Current Python behavior changed; review native expectations for {label}/{case['id']}.")
            ids.add(observation["id"])
            cases.setdefault(symbol, []).append(observation)
        if len(cases) != expected:
            raise ValueError(f"Expected {expected} symbols for {label}, observed {len(cases)}")
        groups.append({"name": label, "symbols": [
            {"name": name, "symbol_sha256": symbols[name], "cases": cases[name]} for name in sorted(cases)
        ]})
    data = {"schema": "dragons.python-reference.profile-core-and-arithmetic.v1", "upstream_commit": actual_commit,
            "source": SOURCE, "source_sha256": source_hash, "groups": groups}
    with output.open("wb") as stream, gzip.GzipFile(filename="", fileobj=stream, mode="wb", compresslevel=9, mtime=0) as archive:
        archive.write(json.dumps(data, allow_nan=False, ensure_ascii=False, separators=(",", ":"),
                                 sort_keys=True).encode("utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use the pinned CPython 3.12.7 interpreter with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
