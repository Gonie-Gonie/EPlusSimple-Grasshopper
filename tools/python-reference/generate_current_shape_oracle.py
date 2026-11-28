"""Run reviewed shape scenarios against the current Python implementation."""

import argparse
import gzip
import hashlib
import importlib
import json
import runpy
from pathlib import Path
from types import SimpleNamespace


# The case numbers refer to the ordered, immutable 0.7 input corpus. Changed
# contracts have their own current cases and must not inherit the former ones.
SCENARIOS = {
    "dragon-shape-geometry-core": (0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 11, 12, 13),
    "dragon-shape-opening-adjacency-core": tuple(range(15)),
    "dragon-shape-zone-core": tuple(range(10)),
    "epsimple-shape-core": (0, 2, 3, 4, 6, 8, 11, 13, 15, 16),
}


def canonical(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    root = args.repository_root.resolve()
    src = args.upstream_root.resolve() / "src"
    inventory = json.loads((root / "upstream/main/public-symbol-inventory.json").read_bytes())
    current = {(row["path"], row["symbol"]): row["symbol_hash"] for row in inventory["symbols"]}
    suites = {}
    for suite, indices in SCENARIOS.items():
        package = "epsimple.core" if suite.startswith("epsimple") else "idragon.dragon"
        modules = {name: importlib.import_module(f"{package}.{name}") for name in ("shape", "construction", "hvac", "profile")}
        modules["dragon"] = importlib.import_module("idragon.dragon")
        for module in modules.values():
            if not Path(module.__file__).resolve().is_relative_to(src):
                raise ValueError(f"{module.__name__} did not load from the pinned checkout")
        archive = json.loads((root / f"fixtures/reference/python-0.7.0/{suite}-oracle.json").read_bytes())
        script = root / "tools/python-reference" / f"generate_{suite.replace('-', '_')}_oracle.py"
        execute = runpy.run_path(str(script))["_execute_case"]
        cases = {}
        for i in indices:
            case = archive["cases"][i]
            facts = execute(case.get("code", case["id"]), SimpleNamespace(**modules))
            encoded = canonical(facts)
            digest = "sha256:" + hashlib.sha256(encoded).hexdigest()
            if encoded != canonical(case["python"]["facts"]) or digest != case["python"]["facts_sha256"]:
                raise ValueError(f"Python observations changed for {case['id']}; review its native comparison")
            cases[i] = {"id": case["id"], "python_sha256": digest, "python": facts}
        targets = []
        for target in archive["target_receipts"]:
            symbol = target["symbol"]
            related = [i for i, case in enumerate(archive["cases"]) if symbol in case["target_symbols"]]
            if (related and all(i in cases for i in related)
                    and target["symbol_hash"] == current.get((target["path"], symbol))):
                targets.append({"symbol": symbol, "sha256": target["symbol_hash"], "cases": related})
        shape_path = Path(modules["shape"].__file__).resolve().relative_to(src.parent).as_posix()
        suites[suite] = {"path": shape_path, "cases": cases, "targets": targets}
    result = {"upstream_commit": inventory["upstream_commit"], "suites": suites}
    args.output.write_bytes(gzip.compress(canonical(result) + b"\n", mtime=0))


if __name__ == "__main__":
    main()
