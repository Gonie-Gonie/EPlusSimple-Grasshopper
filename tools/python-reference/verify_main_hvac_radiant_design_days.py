"""Compare upstream and native positive-radiant emitters on two EnergyPlus 26.2 design days."""

import argparse
import hashlib
import importlib.util
import json
import re
import subprocess
from pathlib import Path


WEATHER = "USA_CO_Golden-NREL.724666_TMY3"
WEATHER_HASHES = {
    ".ddy": "de71aca2091cd73075b2f001b6a53cd27973acea0d70ae295b4564d1cd2489d1",
    ".epw": "c184b947cd34d41c6d6474d63d66dbb82bc0e6cae4c888edcf837348282bce7f",
}
BASEBOARDS = {
    "Radiator Boiler custom": ("Water", "GetHWBaseboardInput"),
    "Radiator Steam custom": ("Steam", "GetSteamBaseboardInput"),
    "ElectricRadiator electric custom": ("Electric", "GetElectricBaseboardInput"),
}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def generate_originals(repo, upstream, out):
    from epsimple.core import GreenRetrofitModel
    from idragon.dragon import hvac
    from idragon.dragon.profile import Schedule, ScheduleType

    fixture = json.loads((repo / "fixtures/reference/python-0.8.2/hvac-terminal-emission.json").read_bytes())
    source = upstream / fixture["source"]
    pin = subprocess.check_output(["git", "-C", upstream, "rev-parse", "HEAD"], text=True).strip()
    grm = repo / fixture["grm"]
    if (Path(hvac.__file__).resolve() != source or fixture["upstream_commit"] != pin
            or fixture["source_sha256"] != "sha256:" + sha(source) or fixture["grm_sha256"] != sha(grm)):
        raise ValueError("The reference model or HVAC source differs from the qualified 0.8.2 fixture.")
    spec = importlib.util.spec_from_file_location("terminal_inputs", Path(__file__).with_name("generate_main_hvac_terminals.py"))
    inputs = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(inputs)
    for _, _, _, terminal in inputs.products(hvac):
        if terminal.name not in BASEBOARDS:
            continue
        kind, _ = BASEBOARDS[terminal.name]
        model = GreenRetrofitModel.from_grjson(str(grm)).to_dragon()
        zone = model.zone[0]
        zone.profile.hvac_availability = Schedule.from_constant("Terminal availability", 1, ScheduleType.ONOFF)
        zone.supply = hvac.SupplyGroup([terminal])
        doc = model.to_idf("use")
        (out / f"{kind}-upstream.idf").write_text(str(doc), encoding="utf8")
        equipment = doc["ZoneHVAC:Baseboard:RadiantConvective:" + kind][0]
        design = equipment if kind == "Electric" else doc["ZoneHVAC:Baseboard:RadiantConvective:" + kind + ":Design"][0]
        design["Fraction of Radiant Energy Incident on People"] = 0
        total = sum(surface.area for surface in zone.surface)
        for i, surface in enumerate(zone.surface, 1):
            equipment[f"Surface {i} Name"] = surface.name
            equipment[f"Fraction of Radiant Energy to Surface {i}"] = surface.area / total
        (out / f"{kind}-distributed.idf").write_text(str(doc), encoding="utf8")
    return {"upstream_commit": pin, "grm_sha256": sha(grm)}


def verify(repo, upstream, tools, out):
    result = generate_originals(repo, upstream, out)
    engine = tools / "energyplus/26.2.0-4bd7a1f26f"
    executable = engine / "energyplus.exe"
    version = subprocess.check_output([executable, "--version"], text=True).strip()
    if "26.2.0-4bd7a1f26f" not in version:
        raise ValueError(f"Unexpected EnergyPlus executable: {version}")
    result.update(energyplus=version, energyplus_sha256=sha(executable), runs=[])
    weather = engine / "WeatherData" / WEATHER
    for ext, checksum in WEATHER_HASHES.items():
        if sha(Path(str(weather) + ext)) != checksum:
            raise ValueError(f"Unexpected Golden weather {ext} file")
    ddy = Path(str(weather) + ".ddy").read_text("latin1")
    text = "\n".join(line.split("!", 1)[0] for line in ddy.splitlines())
    days = re.findall(r"(?im)^\s*SizingPeriod:DesignDay\s*,[^;]+;", text)
    if len(days) < 2:
        raise ValueError("Golden winter and summer design days are unavailable.")
    for kind, input_routine in BASEBOARDS.values():
        for origin in ("upstream", "distributed", "native"):
            key = f"{kind}-{origin}"
            bare = out / (key + ".idf")
            idf = out / (key + "-design-days.idf")
            idf.write_text(bare.read_text("utf8") + "\n" + days[0] + "\n" + days[-1] + "\n", encoding="utf8")
            dst = out / key
            completed = subprocess.run([executable, "-D", "-w", Path(str(weather) + ".epw"), "-d", dst, idf], capture_output=True)
            (out / (key + ".log")).write_bytes(completed.stdout + completed.stderr)
            error_file = dst / "eplusout.err"
            errors = error_file.read_text("utf8").splitlines()
            severe = [line.strip() for line in errors if "** Severe  **" in line]
            fatal = [line.strip() for line in errors if "**  Fatal  **" in line]
            if origin == "upstream":
                valid = (completed.returncode == 1 and len(severe) == len(fatal) == 1 and input_routine in severe[0]
                         and "number of surface/radiant fraction groups entered was less than the allowable minimum" in severe[0])
            else:
                valid = (completed.returncode == 0 and not severe and not fatal
                         and any("EnergyPlus Completed Successfully" in line for line in errors))
            result["runs"].append(dict(case=key, exit=completed.returncode, passed=valid, severe=severe, fatal=fatal,
                                       idf_sha256=sha(idf), error_report_sha256=sha(error_file)))
    summary = out / "design-day-summary.json"
    summary.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf8")
    if not all(run["passed"] for run in result["runs"]):
        raise ValueError(f"Unexpected EnergyPlus design-day result. See {summary}")
    print("Verified all nine EnergyPlus design-day runs.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("repository-root", "upstream-root", "managed-tools", "output"):
        parser.add_argument("--" + name, required=True, type=Path)
    args = parser.parse_args()
    verify(args.repository_root.resolve(), args.upstream_root.resolve(), args.managed_tools.resolve(), args.output.resolve())
