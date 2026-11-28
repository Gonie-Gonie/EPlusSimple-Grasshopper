"""Replay an authored two-zone building through the original model and its real EnergyPlus runtime."""

import hashlib
import inspect
import json
from pathlib import Path


def generate(repository: Path, upstream: Path, commit: str, idd_path: Path) -> dict:
    from epsimple.core import GreenRetrofitModel
    from idragon import imugi
    from idragon.dragon import hvac, model
    from idragon.idd_capacity_hotfix import ensure_installed

    path = "src/idragon/dragon/model.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    real = Path(model.__file__).resolve()
    digest = lambda src: hashlib.sha256(src.read_bytes()).hexdigest()
    if (inventory["upstream_commit"] != commit or real != (upstream / path).resolve() or "sha256:"+digest(real)
            != next(f["content_hash"] for f in inventory["files"] if f["path"] == path)):
        raise ValueError("Loaded EnergyModel differs from the locked source.")
    runtime = idd_path.resolve().parent
    manifest = json.loads((repository / "resources/runtime/manifest.template.json").read_bytes())
    for filename, key in (("energyplus.exe", "energyplus_exe_sha256"), ("ExpandObjects.exe", "expandobjects_sha256"), ("Energy+.idd", "energyplus_idd_sha256")):
        if digest(runtime / filename) != manifest[key]:
            raise ValueError(f"EnergyModel qualification requires the pinned {filename}.")
    weather = runtime / "WeatherData/USA_IL_Chicago-OHare.Intl.AP.725300_TMY3.epw"
    grm = "fixtures/compatibility/0.8.1/two-zone-one-sided-adjacency-shared-hp.grm"
    instance = GreenRetrofitModel.from_grjson(str(repository / grm)).to_dragon()
    if not isinstance(instance, model.EnergyModel):
        raise ValueError("Expected the original IDragon EnergyModel from the GRM converter.")
    original_cache = imugi.IDD.loaded
    imugi.IDD.loaded = {}
    hooks = [(cls, attr, inspect.getattr_static(cls, attr)) for cls, attr in (
        (hvac.DemandBranchAppender, "run"), (hvac.EquipmentListAppender, "count_current_equipments"),
        (hvac.SequentialLoadFractionController, "find_target_equipment_number"))]

    def rows(doc, typ):
        result = []
        for obj in doc[typ]:
            fields = [getattr(v, "value", v) for v in obj.values()]
            while fields and fields[-1] is None:
                fields.pop()
            result.append(fields)
        return result

    try:
        ensure_installed()
        unconditioned = model.EnergyModel("No zones")
        class_info = {"default_axis": unconditioned.north_axis, "terrain": unconditioned.terrain.value,
                      "zone_count": len(unconditioned.zone), "pv_count": len(unconditioned.pv), "wind_count": len(unconditioned.wt),
                      "name": instance.name, "axis": instance.north_axis, "model_terrain": instance.terrain}
        supplied = list(instance.zone)
        mutable = model.EnergyModel(" ", zone=supplied)
        supplied.pop()
        class_info["blank_name"] = mutable.name
        class_info["supplied_count_after_mutation"] = len(mutable.zone)
        labels = {k: [o.name for o in getattr(instance, k)] for k in (
            "surfaces", "used_constructions", "used_layers", "used_profiles", "conditioned_zones","unconditioned_zones")}
        for k in ("used_constructions", "used_layers"):
            labels[k].sort()
        both = {}
        for mode in ("use", "demand"):
            doc = instance.to_idf(mode)
            both[mode] = {typ: rows(doc, typ) for typ in ("ZoneHVAC:EquipmentList", "ZoneTerminalUnitList",
                "HVACTemplate:Thermostat", "HVACTemplate:Zone:IdealLoadsAirSystem", "Meter:Custom", "Output:Table:Monthly")}
            result = instance.run(str(weather), mode=mode, ep_dir=str(runtime), verbose=False)
            if result.err is not None and any(result.err.get("type", []) == "Severe"):
                raise ValueError(f"Original {mode} run emitted severe diagnostics.")
            if mode == "demand":
                frame = result.get_demand_monthly(expected_system_count=len(instance.conditioned_zones))
            else:
                frame = result.get_monthly_table("ElectricityBalanceMonthly", {"purchased": "ElectricityPurchased:Facility [kWh]"})
            both[mode]["monthly_kwh"] = {col: list(frame[col]) for col in frame}
        manual = model.EnergyModel.create_default_idf()
        baseline = len(manual["Output:Table:Monthly"])
        model.EnergyModel.add_demand_outputs(manual, [])
        empty_delta = len(manual["Output:Table:Monthly"]) - baseline
        names = [model.EnergyModel.add_demand_system(manual, zone) for zone in instance.zone]
        model.EnergyModel.add_demand_outputs(manual, names)
        def rejection(call):
            try:
                call()
            except ValueError as exc:
                return str(exc)
            raise ValueError("Expected original input rejection.")
        duplicate = rejection(lambda: model.EnergyModel.add_demand_system(manual, instance.zone[0]))
        too_many = rejection(lambda: model.EnergyModel.add_demand_outputs(manual, [f"Equipment {n}" for n in range(1201)]))
        first_supply = instance.zone[0].supply
        instance.zone[0].supply = None
        partial = {"conditioned": [z.name for z in instance.conditioned_zones],
                   "unconditioned": [z.name for z in instance.unconditioned_zones],
                   "rejection": rejection(lambda: model.EnergyModel.add_demand_system(manual, instance.zone[0]))}
        instance.zone[0].supply = first_supply
        selected = {s["symbol"]:s["symbol_hash"] for s in inventory["symbols"] if s["path"] == path
                    and s["symbol"].startswith("EnergyModel") and s["symbol"] != "EnergyModel.create_default_idf"}
        return {"schema":"dragons.python-reference.idragon-model.v1","symbols":{path:selected},"upstream_commit":commit,
                "grm":grm,"grm_sha256":digest(repository/grm),"weather":weather.name,"weather_sha256":digest(weather),"class":class_info,
                "projections":labels,"modes":both,"direct":{"names":names,"empty_delta":empty_delta,"duplicate":duplicate,
                "too_many":too_many,"partial":partial,"meters":rows(manual,"Meter:Custom")} }
    finally:
        imugi.IDD.loaded = original_cache
        for cls, attr, descriptor in hooks:
            setattr(cls, attr, descriptor)
