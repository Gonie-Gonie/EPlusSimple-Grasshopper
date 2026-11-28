"""Observe GRM source resources, defaults and rejected inputs with the current Python classes."""

import argparse
import hashlib
import json
import os
import subprocess
import sys
from enum import Enum
from pathlib import Path
from types import SimpleNamespace


def generate(repo: Path, upstream: Path, out: Path) -> None:
    from epsimple.core import hvac

    lock = json.loads((repo / "upstream/main.lock.json").read_bytes())
    inv = json.loads((repo / "upstream/main/public-symbol-inventory.json").read_bytes())
    path = "src/epsimple/core/hvac.py"
    pin = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    file_hash = "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()
    file = next(row for row in inv["files"] if row["path"] == path)
    if (pin != inv["upstream_commit"] or pin != lock["commit"] or Path(hvac.__file__).resolve() != upstream / path
            or file["content_hash"] != file_hash):
        raise ValueError("Source and inventory must identify the loaded pinned HVAC module.")
    fields = {
        "HeatPump": {"fuel": "fuel_type", "heating_cop":"cop_heating", "cooling_cop":"cop_cooling",
                     "heating_capacity":"capacity_heating", "cooling_capacity":"capacity_cooling"},
        "Chiller": {"compressor_type":"compressor_type", "coolingtower_type":"coolingtower_type",
                    "coolingtower_control":"coolingtower_control", "cop":"cop_cooling",
                    "capacity":"capacity_cooling", "coolingtower_capacity":"coolingtower_capacity"},
        "AbsorptionChiller": {"boiler_fuel":"fuel_type", "boiler_efficiency":"boiler_efficiency",
                              "cop":"cop_cooling", "capacity":"capacity_cooling"},
        "SteamBoiler": {"fuel":"fuel_type", "efficiency":"efficiency", "capacity":"capacity_heating"},
        "Boiler": {"fuel":"fuel_type", "efficiency":"efficiency", "capacity":"capacity_heating"},
        "DistrictHeating": {}, "DistrictCooling": {},
    }
    explicit = {"fuel_type":"natural_gas", "cop_cooling":3.25, "cop_heating":2.75,
                "capacity_cooling":6700.5, "capacity_heating":3900.75, "efficiency":0.915,
                "boiler_efficiency":0.875, "coolingtower_capacity":22500.25, "coolingtower_type":"closed",
                "coolingtower_control":"two-speed","compressor_type":"screw"}
    enum_fields = {"fuel_type":hvac.Fuel, "coolingtower_type":hvac.CoolingTowerType,
                   "coolingtower_control":hvac.CoolingTowerControl, "compressor_type":hvac.CompressorType}
    groups = []
    for tag, cls in hvac.SourceSystem.TYPE_MAPPER.items():
        name = cls.__name__
        aliases = fields[name]
        fullest = {key:explicit[key] for key in aliases.values()}
        minimal = {key:value for key,value in fullest.items() if key in enum_fields}
        inputs = [("default", minimal), ("explicit", fullest)]
        for attr,key in aliases.items():
            mutations = [entry.value for entry in enum_fields[key]] + ["undefined-token"] if key in enum_fields else [None, -1.5, 0, 0.75, 1.25]
            inputs.extend((f"{attr}-{i}",{**fullest,key:value}) for i,value in enumerate(mutations))
        probes = []
        for case, input_fields in inputs:
            record = {"name":f"Heat source {case}", "id":f"SRCE-{tag}-{case}", **input_fields}
            try:
                obj = cls.from_json(SimpleNamespace(**record))
            except (TypeError, ValueError) as exc:
                probes.append({"case":case,"input":record,"accepted":False,"error":type(exc).__name__})
                continue
            expected = {"ID":obj.ID, "name":obj.name}
            for attr in aliases:
                value = getattr(obj,attr)
                expected[attr] = value.value if isinstance(value,Enum) else value
            probes.append({"case":case,"input":record,"accepted":True,"state":expected})
        symbols = [name+"."+p for p in ["ID","from_json",*aliases]]
        supported = None
        for key in ("SUPPORTED_FUELS","SUPPORTED_BOILER_FUELS"):
            if hasattr(cls,key):
                supported = {"symbol":name+"."+key,"values":[member.value for member in getattr(cls,key)]}
                symbols.append(name+"."+key)
        hashes={row["symbol"]:row["symbol_hash"] for row in inv["symbols"] if row["path"]==path and row["symbol"] in symbols}
        if set(hashes)!=set(symbols): raise ValueError(f"Missing source property in inventory: {name}")
        groups.append({"class":name,"type":tag,"attributes":list(aliases),"symbols":hashes,"supported":supported,"cases":probes})
    if set(fields)!={g["class"] for g in groups}: raise ValueError("Upstream source resource classes changed.")
    out.parent.mkdir(parents=True,exist_ok=True)
    out.write_text(json.dumps({"schema":"dragons.python-reference.main-hvac-sources.v1","upstream_commit":pin,
        "source":path,"source_sha256":file_hash,"groups":groups},ensure_ascii=False,indent=2,allow_nan=False)+"\n",encoding="utf-8",newline="\n")


if __name__ == "__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--repository-root",type=Path,required=True)
    p.add_argument("--upstream-root",type=Path,required=True)
    p.add_argument("--output",type=Path,required=True)
    a=p.parse_args()
    if sys.version_info[:3]!=(3,12,7) or os.environ.get("PYTHONHASHSEED")!="0":
        raise SystemExit("CPython 3.12.7 and PYTHONHASHSEED=0 are required.")
    generate(a.repository_root.resolve(),a.upstream_root.resolve(),a.output.resolve())
