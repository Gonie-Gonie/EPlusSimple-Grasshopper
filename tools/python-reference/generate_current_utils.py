"""Execute validation decorators and exercise the live upstream GRM input template."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys


def generate(repository, upstream, output):
    from epsimple import utils as simple
    from idragon import utils as dragon

    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    if inventory["upstream_commit"] != commit:
        raise ValueError("The utility sources must come from the current upstream commit.")
    symbols = {}
    for path, module, names in (("src/epsimple/utils.py", simple, {"GRJSON_FORMAT"}),
                                ("src/idragon/utils.py", dragon, {"validate_enum", "validate_range", "validate_type"})):
        source = (upstream / path).resolve()
        digest = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
        if Path(module.__file__).resolve() != source or digest != next(f["content_hash"] for f in inventory["files"] if f["path"] == path):
            raise ValueError("Module identity differs from the current inventory.")
        symbols.update({r["symbol"]:r["symbol_hash"] for r in inventory["symbols"] if r["path"] == path and r["symbol"] in names})
    suite = runpy.run_path(str(repository / "tools/python-reference/generate_utils_core_oracle.py"))
    frozen = json.loads((repository / "fixtures/reference/python-0.7.0/utils-core-oracle.json").read_bytes())
    old = {c["id"]:c["python"] for c in frozen["cases"]}
    cases = []
    for item in suite["case_definitions"]():
        result = suite["_execute"](item, simple.GRJSON_FORMAT, dragon.validate_enum, dragon.validate_range, dragon.validate_type)
        if item["id"] not in {"grjson-format.exact-defaults", "validate-enum.rejection-surface",
                              "validate-range.none-and-nonfinite", "validate-range.rejection-surface"} and result != old[item["id"]]:
            raise ValueError("The scoped utility case changed and requires review: " + item["id"])
        cases.append({**item, "python":result})
    payload = {"schema":"dragons.python-reference.current-utils.v1","upstream_commit":commit,"symbols":symbols,"cases":cases}
    output.write_text(json.dumps(payload, ensure_ascii=False, sort_keys=True, indent=2) + "\n", encoding="utf8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
