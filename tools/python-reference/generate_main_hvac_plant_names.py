"""Observe the IDF names assigned by the locked source and condenser-loop classes."""

import argparse
import hashlib
import inspect
import json
import os
import subprocess
import sys
from pathlib import Path


def source_catalog(hvac, name, capacity, tower):
    boiler = hvac.Boiler(name, hvac.Fuel.NATURALGAS, 0.9, capacity)
    yield hvac.HeatPump(name, hvac.Fuel.ELECTRICITY, 3.2, 2.8, capacity, capacity), None
    yield boiler, None
    yield hvac.SteamBoiler(name, hvac.Fuel.NATURALGAS, 0.85, capacity), None
    yield hvac.DistrictHeating(name, capacity), None
    yield hvac.DistrictCooling(name, capacity), None
    for compressor in hvac.CompressorType:
        yield hvac.Chiller(name, 4.5, capacity, compressor, tower), compressor.value
    generator = hvac.Boiler("Generator " + name, hvac.Fuel.NATURALGAS, 0.9, capacity)
    yield hvac.AbsorptionChiller(name, 0.85, capacity, generator, tower), None


def generate(repository, upstream, output):
    from idragon.dragon import hvac

    path = "src/idragon/dragon/hvac.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    source_hash = "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()
    file = next(row for row in inventory["files"] if row["path"] == path)
    pin = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    if (Path(hvac.__file__).resolve() != upstream / path or file["content_hash"] != source_hash
            or pin != inventory["upstream_commit"] or pin != lock["commit"]):
        raise ValueError("The loaded plant model must match the current locked source.")
    if not (inspect.isabstract(hvac.SourceSystem) and inspect.isabstract(hvac.CoolingTower)):
        raise ValueError("Expected abstract HVAC source and cooling tower contracts.")
    names = ("objname", "loopname", "demandbranchlistname", "demandsplittername", "demandmixername",
             "supplybranchlistname", "supplysplittername", "supplymixername")
    symbols = set()
    sources = []
    towers = []
    for name, capacity in (("Library A", None), ("East-Wing_2", 42000.75)):
        tower = hvac.OpenSingleSpeedCoolingTower("Source tower", capacity)
        for obj, compressor in source_catalog(hvac, name, capacity, tower):
            family = type(obj).__name__
            state = {"idf_objtypename": obj.idf_objtypename}
            fields = names if family != "HeatPump" else ("objname", "loopname", "terminalunitlistname")
            raw = obj.to_idf_object()
            main = next((o for o in raw if o.idd.name.casefold() == obj.idf_objtypename.casefold()
                         and next(iter(o.data.values())) == obj.idf_objname), None)
            if main is None:
                raise ValueError(f"Source name did not identify {family} among {[o.idd.name for o in raw]}")
            for suffix in fields:
                key = "idf_" + suffix
                state[key] = getattr(obj, key)
                if (suffix != "loopname" or family != "HeatPump") and not any(
                    next(iter(o.data.values())) == state[key] for o in raw
                ):
                    raise ValueError(f"No emitted source object provides {family}.{key}")
                symbols.add("SourceSystem." + key)
            symbols.update(("SourceSystem.idf_objtypename", family + ".idf_objtypename"))
            if family in ("DistrictHeating", "DistrictCooling"):
                for key in ("idf_inletnodename", "idf_outletnodename"):
                    state[key] = getattr(obj, key)
                    if state[key] not in main.data.values():
                        raise ValueError("District node was absent from the real emitted district supply.")
                    symbols.add(family + "." + key)
                key = "SETPOINT_TEMPERATURE_DEFAULT"
                state[key] = getattr(obj, key)
                symbols.add(family + "." + key)
                if family == "DistrictHeating":
                    key = "RETURN_TEMPERATURE_DEFAULT"
                    state[key] = getattr(obj, key)
                    sizing = next(o for o in raw if o.idd.name == "Sizing:Plant")
                    if sizing["Loop Design Temperature Difference"] != obj.SETPOINT_TEMPERATURE_DEFAULT - state[key]:
                        raise ValueError("District heating design temperature difference changed.")
                    symbols.add(family + "." + key)
            sources.append({"class": family, "name": name, "capacity": capacity, "compressor": compressor, "state": state})
        for family in ("OpenSingleSpeedCoolingTower", "OpenTwoSpeedCoolingTower", "ClosedSingleSpeedCoolingTower", "ClosedTwoSpeedCoolingTower"):
            tower = getattr(hvac, family)("Condenser " + name, capacity)
            chiller = hvac.Chiller(name, 4.5, capacity, hvac.CompressorType.TURBO, tower)
            raw = tower.to_idf_object(chiller)
            state = {"idf_objtypename": tower.idf_objtypename}
            symbols.update(("CoolingTower.idf_objtypename", family + ".idf_objtypename"))
            for suffix in names:
                key = "idf_get_" + suffix
                state[key] = getattr(tower, key)(chiller)
                if not any(next(iter(o.data.values())) == state[key] for o in raw):
                    raise ValueError(f"No IDF output provides {family}.{key} = {state[key]}")
                symbols.add("CoolingTower." + key)
            towers.append({"class": family, "name": name, "capacity": capacity, "state": state})
    hashes = {row["symbol"]: row["symbol_hash"] for row in inventory["symbols"] if row["path"] == path and row["symbol"] in symbols}
    if set(hashes) != symbols:
        raise ValueError("Plant naming public inventory changed.")
    result = {"schema": "dragons.python-reference.main-hvac-plant-names.v1", "upstream_commit": pin,
              "source": path, "source_sha256": source_hash, "symbols": hashes, "sources": sources, "towers": towers}
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise SystemExit("CPython 3.12.7 and PYTHONHASHSEED=0 are required.")
    generate(args.repository_root.resolve(), args.upstream_root.resolve(), args.output.resolve())
