"""Observe the active IDF output and graph references of five construction writers."""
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


def generate(repository, upstream, output):
    from idragon.dragon import construction

    path = "src/idragon/dragon/construction.py"
    source = (upstream / path).resolve()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    digest = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    if (source != Path(construction.__file__).resolve() or lock["commit"] != commit or commit != inventory["upstream_commit"]
            or digest != next(f["content_hash"] for f in inventory["files"] if f["path"] == path)):
        raise ValueError("Construction must be imported from the exact upstream inventory.")
    suite = runpy.run_path(str(repository / "tools/python-reference/generate_dragon_construction_to_idf_object_oracle.py"))
    cases = []
    for index, definition in enumerate(suite["case_definitions"]()):
        measured = suite["_execute_case"](definition["id"], construction)
        cases.append({"id": definition["id"], "index": index, "symbol": definition["symbol"],
                      "facts": measured})
    names = {case["symbol"] for case in cases}
    symbols = {s["symbol"]: s["symbol_hash"] for s in inventory["symbols"]
               if s["path"] == path and s["symbol"] in names}
    if len(cases) != 10 or len(symbols) != 5:
        raise ValueError("The reviewed IDF construction scenarios changed.")
    result = {"schema": "dragons.python-reference.current-construction-idf.v1", "upstream_commit": commit,
              "source": path, "source_sha256": digest, "symbols": symbols, "cases": cases}
    with output.open("wb") as stream, gzip.GzipFile(filename="", fileobj=stream, mode="wb", mtime=0) as archive:
        archive.write(json.dumps(result, ensure_ascii=False, sort_keys=True, separators=(",", ":"),
                                 allow_nan=False).encode("utf8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
