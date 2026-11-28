"""Observe current constants as complete runtime families, including directory and package contracts."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def generate(repository, upstream, output):
    from epsimple import constants

    source_path = "src/epsimple/constants.py"
    source = (upstream / source_path).resolve()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    if (Path(constants.__file__).resolve() != source or commit != inventory["upstream_commit"]
            or "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest() != next(f["content_hash"] for f in inventory["files"] if f["path"] == source_path)):
        raise ValueError("The current constants module does not match the pinned source.")
    cases = {}
    for name in ("Unit", "ConvectionHeatTransfer", "Site2Source", "Site2CO2", "Site2Cost", "AUTOID_PREFIX", "SpecialTag"):
        family = getattr(constants, name)
        members = [{"name":key, "canonical":item.name, "value":item.value, "round_trip":family(item.value) is item}
                   for key, item in family.__members__.items()]
        try:
            family("missing-token")
        except ValueError:
            bad = "ValueError"
        else:
            raise ValueError("Unknown enum value accepted.")
        cases[name] = {"members":members,"iteration":[x.name for x in family],"unknown":bad,
                       "base":"str" if issubclass(family, str) else "float"}
    dirs = {}
    for name in ("PROFILE_DIR", "CONSTRUCTION_DIR", "WEATHER_META_DIR", "WEATHER_DATA_DIR"):
        directory = getattr(constants.Directory, name)
        relative = directory.relative_to(upstream).as_posix()
        files = {p.relative_to(directory.parent).as_posix():"sha256:" + hashlib.sha256(p.read_bytes()).hexdigest()
                 for p in sorted(directory.glob("*.csv"))}
        dirs[name] = {"role":relative, "files":files}
        cases["Directory." + name] = dirs[name]
    sample = constants.Directory()
    sample.PROFILE_DIR = Path("probe")
    cases["Directory"] = {"roles":dirs,"mutable_instance":sample.PROFILE_DIR != constants.Directory.PROFILE_DIR}
    package=constants.PackageInfo()
    package.NAME="probe"
    cases["PackageInfo"]={"name":constants.PackageInfo.NAME,"version":list(constants.PackageInfo.VERSION),
                          "runtime":list(constants.PackageInfo.REQUIRED_PYTHON),"mutable_instance":package.NAME != constants.PackageInfo.NAME}
    cases["PackageInfo.NAME"]={"name":constants.PackageInfo.NAME}
    cases["PackageInfo.REQUIRED_PYTHON"]={"version":list(constants.PackageInfo.REQUIRED_PYTHON),
                                         "runtime_meets_requirement":sys.version_info[:2] >= constants.PackageInfo.REQUIRED_PYTHON}
    symbols={r["symbol"]:r["symbol_hash"] for r in inventory["symbols"] if r["path"] == source_path and r["symbol"] in cases}
    if len(symbols) != 15:
        raise ValueError("Unexpected current constants domain.")
    payload={"schema":"dragons.python-reference.current-constant-families.v1","upstream_commit":commit,"source":source_path,"symbols":symbols,"cases":cases}
    output.write_text(json.dumps(payload, ensure_ascii=False, sort_keys=True, indent=2) + "\n", encoding="utf8", newline="\n")


if __name__ == "__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--repository-root",type=Path,required=True)
    parser.add_argument("--upstream-root",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    options=parser.parse_args()
    if sys.version_info[:3] != (3,12,7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root,options.upstream_root,options.output)
