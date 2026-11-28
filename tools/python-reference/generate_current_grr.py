"""Run the current GRR wrapper on real GRM inputs and deterministic, nonzero monthly tables."""
from __future__ import annotations

import argparse
import calendar
import gzip
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def generate(repository, upstream, output):
    import pandas as pd
    from epsimple.core import model as m
    from idragon.launcher import EnergyPlusResult

    path = "src/epsimple/core/model.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    source = (upstream / path).resolve()
    digest = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    if (source != Path(m.__file__).resolve() or commit != inventory["upstream_commit"] or commit != lock["commit"]
            or digest != next(f["content_hash"] for f in inventory["files"] if f["path"] == path)):
        raise ValueError("The current model module must match the pinned public inventory.")
    names = {row["symbol"]: row["symbol_hash"] for row in inventory["symbols"]
             if row["path"] == path and (row["symbol"] == "GreenRetrofitResult" or row["symbol"].startswith("GreenRetrofitResult."))}
    reports = {
        "EndUseEnergyConsumptionElectricityMonthly":
            {"HEATING [kWh]": 17, "COOLING [kWh]": 11, "INTERIORLIGHTS [kWh]": 4, "EXTERIORLIGHTS [kWh]": 1,
             "INTERIOREQUIPMENT [kWh]": 6, "FANS [kWh]": 3, "PUMPS [kWh]": 2, "HEATRECOVERY [kWh]": 1,
             "WATERSYSTEMS [kWh]": 99},
        "EndUseEnergyConsumptionNaturalGasMonthly": {"HEATING [kWh]": 8, "WATERSYSTEMS [kWh]": 101},
        "EndUseEnergyConsumptionPropaneMonthly": {"HEATING [kWh]": 4},
        "EndUseEnergyConsumptionDieselMonthly": {"HEATING [kWh]": 3},
        "EndUseEnergyConsumptionCoalMonthly": {"HEATING [kWh]": 2},
        "EPS_DISTRICT_MONTHLY": {"DISTRICTHEATINGWATER:PLANT [kWh]": 7, "DISTRICTCOOLING:PLANT [kWh]": 5},
        "ELECTRICITYBALANCEMONTHLY": {"ELECTRICITYPRODUCED:FACILITY [kWh]": 18, "ELECTRICITYSURPLUSSOLD:FACILITY [kWh]": 5},
    }
    inputs = {report:{col:[float(scale * i) for i in range(1, 13)] for col, scale in columns.items()}
              for report, columns in reports.items()}
    inputs["ELECTRICITYBALANCEMONTHLY"]["ELECTRICITYSURPLUSSOLD:FACILITY [kWh]"][4] = 150.0
    demand_inputs = {"EPS_DEMAND_MONTHLY": {"EPS_DEMAND_HEATING [kWh]": [36.125 * i for i in range(1, 13)],
                    "EPS_DEMAND_COOLING [kWh]": [2.375 * (13 - i) for i in range(1, 13)]}}

    def simulation(raw):
        result = EnergyPlusResult()
        result.tbl = {report: pd.DataFrame(values, index=list(calendar.month_name)[1:]) for report, values in raw.items()}
        return result

    cases = []
    with tempfile.TemporaryDirectory() as folder:
        for model_ref, has_demand in (("ashrae_140_modified_grm", False), ("ashrae_140_modified_grm", True),
                                      ("kitchen_sink_grm", True)):
            file = upstream / lock["fixtures"][model_ref]
            model = m.GreenRetrofitModel.from_grjson(str(file))
            result = m.GreenRetrofitResult(model, simulation(demand_inputs) if has_demand else None, simulation(inputs))
            tree = result.to_dict()
            destination = Path(folder) / "result.grr"
            result.write(str(destination))
            file_bytes = destination.read_bytes()
            if json.loads(file_bytes) != json.loads(json.dumps(tree)) or result.area <= 0:
                raise ValueError("The Python GRR on disk differs from its public result tree.")
            demand = result.to_demands()
            absent = EnergyPlusResult()
            absent.err = []
            try:
                m.GreenRetrofitResult(model, None, absent)
            except Exception as exc:
                missing = type(exc).__name__
            else:
                raise ValueError("Python unexpectedly accepted a simulation without output tables.")
            unsupported_input = json.loads(file.read_bytes())
            heat_pump = unsupported_input["resources"]["source_systems"]["heatpump"][0]["id"]
            unsupported_input["building"]["hotwater_source_system_ids"] = [heat_pump]
            bad_path = Path(folder) / "unsupported.grm"
            bad_path.write_text(json.dumps(unsupported_input, ensure_ascii=False), encoding="utf8")
            try:
                unsupported = m.GreenRetrofitModel.from_grjson(str(bad_path))
                bad_result = m.GreenRetrofitResult(unsupported, None, simulation(inputs))
                bad_result.calc_domestic_hotwater_site_energy()
            except Exception as exc:
                rejected_dhw = type(exc).__name__
            else:
                raise ValueError("Python accepted a heat pump as domestic hot-water server.")
            cases.append({"model": file.name, "model_sha256": "sha256:" + hashlib.sha256(file.read_bytes()).hexdigest(),
                          "has_demand": has_demand, "tree": tree, "digits": result.VALID_DIGITS, "area": result.area,
                          "dhw_gross_monthly": result.get_domestic_hotwater_energy(),
                          "dhw_site": result.calc_domestic_hotwater_site_energy(),
                          "unsupported_dhw_id": heat_pump, "unsupported_dhw_error": rejected_dhw,
                          "demand_raw": None if demand is None else demand.to_dict(orient="list"),
                          "file_ends_in_newline": file_bytes.endswith(b"\n"), "missing_tables_error": missing})
    result = {"schema": "dragons.python-reference.current-grr.v1", "upstream_commit": commit, "source": path,
              "source_sha256": digest, "symbols": names, "use_tables": inputs, "demand_tables": demand_inputs, "cases": cases}
    if len(names) != 15:
        raise ValueError("The public result domain has changed.")
    with output.open("wb") as stream, gzip.GzipFile(filename="", mode="wb", fileobj=stream, mtime=0) as archive:
        archive.write(json.dumps(result, ensure_ascii=False, sort_keys=True, allow_nan=False, separators=(",", ":")).encode("utf8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
