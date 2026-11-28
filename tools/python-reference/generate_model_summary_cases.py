"""Observe the public model summary and zone projections for current GRMs."""

import argparse
from datetime import datetime
import hashlib
import json
import math
from pathlib import Path


def main():
    parser = argparse.ArgumentParser()
    for name in ("repository-root", "upstream-root", "output"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    from epsimple.core import model as original
    if Path(original.__file__).resolve() != args.upstream_root.resolve() / "src/epsimple/core/model.py":
        raise ValueError("The GRM model must come from the pinned Python source.")
    repo = args.repository_root.resolve()
    manifest = json.loads((repo / "fixtures/compatibility/cases.json").read_bytes())
    models = []
    projections = ("exteriorfloors", "exteriorwalls", "exteriorroofs", "exteriorwindows",
                   "conditioned_zones", "unconditioned_zones")
    metrics = ("area", "averaged_exteriorwall_Uvalue", "averaged_exteriorroof_Uvalue",
               "averaged_window_Uvalue", "averaged_lightdensity", "averaged_infiltration")
    for grm in sorted({case["input_grm"] for case in manifest["cases"]}):
        file = repo / grm
        m = original.GreenRetrofitModel.from_grjson(str(file))
        shape = {prop: [entity.ID for entity in getattr(m, prop)] for prop in projections}
        summary = {prop: getattr(m, prop) for prop in metrics}
        for prop in ("current_climate", "vintage_climate", "terrain", "weather", "address", "north_axis"):
            summary[prop] = getattr(m, prop)
        summary["vintage"] = m.vintage.date().isoformat()
        summary["weather_filepath"] = Path(m.weather_filepath).name
        zones = {z.ID: {"is_conditioned": z.is_conditioned, "get_area": z.get_area(m)} for z in m.zone}
        models.append({"grm": grm, "sha256": hashlib.sha256(file.read_bytes()).hexdigest(),
                       "summary": summary, "projections": shape, "zones": zones})
    region = models[0]["summary"]["address"]
    addresses = []
    regions = [original.ADDR_WEATHER_TABLE.index[i] for i in (0, 51, 137, -1)]
    for value in (*regions, region, region + " ", " " + region, region.replace(" ", "  ", 1), region + " 101"):
        try:
            terrain, vintage, current, weather, file = original.address_to_weather(value, datetime(2018, 1, 1))
            expected = [terrain, vintage, current, weather, Path(file).name]
        except original.InvalidAddressError:
            expected = None
        addresses.append({"address": value, "expected": expected})
    shared = next(case["input_grm"] for case in manifest["cases"] if "two-zone-one-sided" in case["input_grm"])
    mixed = original.GreenRetrofitModel.from_grjson(str(repo / shared))
    mixed.zone[-1].supply_systems = []
    conditioning = {"grm": shared, "unassigned": mixed.zone[-1].ID,
                    "heated": [z.ID for z in mixed.conditioned_zones], "unheated": [z.ID for z in mixed.unconditioned_zones]}
    setters = []
    for key, values in (
        ("north_axis", (-360, math.nextafter(-360, 0), -90, 0, 350, math.nextafter(360, 0), 360)),
        ("vintage", ([2018, 1, 1], [2024, 2, 29], [2023, 2, 29], [2018, 13, 1])),
    ):
        for value in values:
            try:
                setattr(mixed, key, value)
                accepted = True
            except ValueError:
                accepted = False
            setters.append({"property": key, "input": value, "accepted": accepted})
    data = {"upstream_commit":manifest["upstream_commit"], "models":models, "addresses":addresses,
            "conditioning":conditioning, "setters":setters}
    args.output.write_text(json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False)+"\n",
                           encoding="utf8", newline="\n")


if __name__ == "__main__":
    main()
