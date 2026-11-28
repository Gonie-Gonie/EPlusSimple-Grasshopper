"""Requalify current construction cases using the reviewed Python and native scenarios."""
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


def write_fixture(repository: Path, upstream: Path, output: Path) -> None:
    from epsimple.core import construction as simple
    from idragon.dragon import construction as dragon

    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    if lock["commit"] != commit or inventory["upstream_commit"] != commit:
        raise ValueError("The upstream checkout and inventory must match the current pin.")
    # Other scenarios use different constructions or fail on changed validation boundaries
    # and are exercised separately. Only include symbols with their complete reviewed input set.
    suites = (
        ("dragon_construction_core", "src/idragon/dragon/construction.py", dragon,
         (0, 1, 2, 3, 4, 13, 14, 15, 16, 17, 18), 15),
        ("dragon_construction_air_boundary_core", "src/idragon/dragon/construction.py", dragon, (0, 1, 2, 3), 2),
        ("epsimple_construction_core", "src/epsimple/core/construction.py", simple, (0, 1, 2, 3, 4, 6, 7, 9), 24),
    )
    groups = []
    for label, source_path, module, selected, expected_count in suites:
        source = (upstream / source_path).resolve()
        sha = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
        if (Path(module.__file__).resolve() != source or
                sha != next(f["content_hash"] for f in inventory["files"] if f["path"] == source_path)):
            raise ValueError(f"Unexpected current source for {label}.")
        symbols = {s["symbol"]: s["symbol_hash"] for s in inventory["symbols"] if s["path"] == source_path}
        case_suite = runpy.run_path(str(repository / "tools/python-reference" / f"generate_{label}_oracle.py"))
        definitions = case_suite["case_definitions"]()
        historical = json.loads((repository / "fixtures/reference/python-0.7.0" /
                                 (label.replace("_", "-") + "-oracle.json")).read_bytes())["cases"]
        coverage = {}
        for index, case in enumerate(definitions):
            for target in case["target_symbols"]:
                coverage.setdefault(target, []).append(index)
        eligible = {name: indexes for name, indexes in coverage.items()
                    if name in symbols and set(indexes) <= set(selected)}
        if len(eligible) != expected_count:
            raise ValueError(f"Unexpected current symbol coverage for {label}: {len(eligible)}")
        cases = []
        for index in selected:
            case = definitions[index]
            facts = (case_suite["CASE_EXECUTORS"][index](module) if module is simple
                     else case_suite["_execute_case"](case["id"], module))
            reviewed = historical[index]
            if reviewed["id"] != case["id"] or facts != reviewed["python"]["facts"]:
                raise ValueError(f"Review changed Python observations for {case['id']}.")
            cases.append({"id": case["id"], "index": index, "python": facts})
        groups.append({"suite": label, "source": source_path, "source_sha256": sha, "cases": cases,
                       "symbols": [{"name": name, "hash": symbols[name], "indexes": eligible[name]}
                                   for name in sorted(eligible)]})
    result = {"schema": "dragons.python-reference.construction-cases.v1", "upstream_commit": commit, "groups": groups}
    with output.open("wb") as stream, gzip.GzipFile(filename="", mode="wb", fileobj=stream, mtime=0) as archive:
        archive.write(json.dumps(result, ensure_ascii=False, sort_keys=True, allow_nan=False,
                                 separators=(",", ":")).encode("utf8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use the pinned CPython 3.12.7 interpreter with PYTHONHASHSEED=0.")
    write_fixture(options.repository_root, options.upstream_root, options.output)
