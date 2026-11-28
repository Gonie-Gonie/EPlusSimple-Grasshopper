"""Exercise the upstream GRM compiler and runner, replacing only the external executable."""

import argparse
from datetime import datetime
import json
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch


def main():
    parser = argparse.ArgumentParser()
    for key in ("repository-root", "upstream-root", "output"):
        parser.add_argument("--" + key, type=Path, required=True)
    args = parser.parse_args()
    from epsimple.core import model as original
    from idragon.imugi import IDF
    if Path(original.__file__).resolve() != args.upstream_root.resolve() / "src/epsimple/core/model.py":
        raise ValueError("The upstream location must match the original GRM module.")
    manifest = json.loads((args.repository_root / "fixtures/compatibility/cases.json").read_bytes())
    input_file = next(c["input_grm"] for c in manifest["cases"] if c["id"] == "ashrae-140-modified")
    model = original.GreenRetrofitModel.from_grjson(str(args.repository_root / input_file))
    types = ("Zone", "BuildingSurface:Detailed", "FenestrationSurface:Detailed", "Window", "Door",
             "ZoneHVAC:IdealLoadsAirSystem", "ZoneHVAC:TerminalUnit:VariableRefrigerantFlow",
             "Output:Table:Monthly")
    modes = {}
    for mode in ("demand", "use"):
        idf = model.to_idf(mode)
        modes[mode] = {kind: [obj[0] for obj in idf[kind]] for kind in types}
    calls = []
    def capture(document, weather):
        mode = "demand" if any(obj[0] == "EPS_DEMAND_MONTHLY" for obj in document["Output:Table:Monthly"]) else "use"
        calls.append({"mode":mode, "weather":Path(weather).name})
        return SimpleNamespace(tbl={"captured":mode}, err=None)

    runs = []
    with patch.object(IDF, "run", capture):
        for requested in (True, False):
            calls.clear()
            result = model.run(calculate_demand=requested)
            runs.append({"requested":requested, "calls":list(calls),
                "has_demand":result.result_demand is not None, "has_use":result.result_use is not None})
    diagnostics = []
    for rows in (None, [("Warning","ignored")], [("Warning","ignored"),("Severe","load invalid"),("Fatal","cannot continue")]):
        frame = None if rows is None else original.pd.DataFrame(rows, columns=["type","title"])
        message = str(original.EnergyPlusError(frame))
        try:
            original.GreenRetrofitResult(model, None, SimpleNamespace(tbl=None, err=frame))
        except original.EnergyPlusError as error:
            if str(error) != message:
                raise ValueError("The result failure must propagate the upstream error message.")
        else:
            raise ValueError("A simulation without tables must fail.")
        diagnostics.append({"rows":rows, "message":message})
    try:
        original.address_to_weather("unknown model route", datetime(2018,1,1))
    except original.InvalidAddressError as error:
        address_error = type(error).__name__
    else:
        raise ValueError("The unknown region was accepted.")
    args.output.write_text(json.dumps({"upstream_commit":manifest["upstream_commit"], "file":input_file,
        "modes":modes, "runs":runs, "diagnostics":diagnostics, "invalid_address":address_error},
        ensure_ascii=False, indent=2) + "\n", encoding="utf8", newline="\n")


if __name__ == "__main__":
    main()
