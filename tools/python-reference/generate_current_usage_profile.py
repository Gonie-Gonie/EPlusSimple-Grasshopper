"""Re-run usage profile scenarios and read the current GRM profile through its public factory."""
from __future__ import annotations

import argparse
import copy
import gzip
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
from types import SimpleNamespace


def generate(repository, upstream, output):
    from epsimple.core import profile

    path = "src/epsimple/core/profile.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    source = (upstream / path).resolve()
    digest = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    if (Path(profile.__file__).resolve() != source or lock["commit"] != commit or inventory["upstream_commit"] != commit
            or digest != next(f["content_hash"] for f in inventory["files"] if f["path"] == path)):
        raise ValueError("The current usage module must match the source inventory.")
    suite = runpy.run_path(str(repository / "tools/python-reference/generate_usage_profile_core_oracle.py"))
    frozen = json.loads((repository / "fixtures/reference/python-0.7.0/usage-profile-core-oracle.json").read_bytes())
    prior = {c["id"]: c for c in frozen["cases"]}
    database_cases = {
        "dhw-heat-per-liter.database-factors", "people-activity-level.database-factors", "profile-csv.packaged-sources",
        "usage-profile-database.alias-topology", "usage-profile-database.mutable-registry",
        "usage-profile-database.type-topology", "usage-profile-dragon.all-database-profiles",
        "usage-profile-extended.database-membership", "usage-profile-lookup.all",
    }
    cases = []
    for item in suite["case_definitions"]():
        observation = suite["_execute"](item["id"], profile.KoreanUsageProfile, profile.KoreanUsageProfileExtended,
                                        profile.Profile, profile.read_csv_without_units)
        case = {"executor": item["executor"], "symbol": item["symbol"], "id": item["id"], "python": observation}
        if item["expected_dotnet"] is not None:
            case["expected_dotnet"] = item["expected_dotnet"]
        if case["id"] not in database_cases and prior[case["id"]] != case:
            raise ValueError(f"Review the native case for {case['id']}.")
        cases.append(case)
    raw_model = json.loads((upstream / lock["fixtures"]["kitchen_sink_grm"]).read_bytes())
    custom = raw_model["resources"]["profiles"][0]
    for label in ("saved", "changed"):
        record = copy.deepcopy(custom)
        if label == "changed":
            record.update(occupant_start=22, occupant_end=6, name="Night shift")
            record["weekly_schedule"]["sunday"] = not bool(record["weekly_schedule"]["sunday"])
            record["vacations"] = [{"start_month": 2, "start_day": 4, "end_month": 2, "end_day": 7}]
        made = profile.KoreanUsageProfile.from_json(json.loads(json.dumps(record), object_hook=lambda s: SimpleNamespace(**s)))
        cases.append({"executor": "from-json", "symbol": "KoreanUsageProfile.from_json", "id": "from-json-" + label,
                      "input": record, "python": {"id": made.ID, "dictionary": made.to_dict()}})
    names = {c["symbol"] for c in cases}
    symbols = {e["symbol"]: e["symbol_hash"] for e in inventory["symbols"] if e["path"] == path and e["symbol"] in names}
    if len(symbols) != 14:
        raise ValueError("Unexpected usage profile domain inventory.")
    result = {"schema": "dragons.python-reference.current-usage-profile.v1", "upstream_commit": commit,
              "source": path, "source_sha256": digest, "symbols": symbols, "cases": cases}
    with output.open("wb") as stream, gzip.GzipFile(filename="", mode="wb", fileobj=stream, mtime=0) as archive:
        archive.write(json.dumps(result, allow_nan=False, sort_keys=True, ensure_ascii=False,
                                 separators=(",", ":")).encode("utf8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
