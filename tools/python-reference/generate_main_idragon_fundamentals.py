"""Observe IDragon's public settings, constants, terrain, and the default IDF from the tracked source."""

import hashlib
import inspect
import json
from pathlib import Path
import runpy


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from idragon import common, constants, imugi
    from idragon.dragon import hvac, model

    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    if inventory["upstream_commit"] != commit:
        raise ValueError("The active inventory and upstream commit disagree.")
    common_path, constants_path, model_path = "src/idragon/common.py", "src/idragon/constants.py", "src/idragon/dragon/model.py"
    paths = {common_path: common, constants_path: constants, model_path: model}
    for path, module in paths.items():
        expected = next(x["content_hash"] for x in inventory["files"] if x["path"] == path)
        if Path(module.__file__).resolve() != (upstream / path).resolve() or expected != "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest():
            raise ValueError(f"The loaded module differs from the pinned source at {path}.")
    common_suite = runpy.run_path(str(Path(__file__).with_name("generate_common_core_oracle.py")))
    versions = []
    for value in ("V26-2-0", "26.2", "V9.06.0", "٢٦_٢", "pre007x11b000", "2026", "1.2.3.4"):
        try:
            result = common.Version(value)
        except ValueError as exc:
            versions.append({"input": value, "error": type(exc).__name__})
            continue
        versions.append({"input": value, "components": list(result), "properties": [result.major, result.minor, result.patch],
                         "formats": {sep: format(result, sep) for sep in ("-", ".", "", "::")},
                         "iddname": result.iddname, "ep_dirname": result.ep_dirname,
                         "coercion": list(common.Version.to_version_anyway(value)),
                         "same_version": common.Version.to_version_anyway(result) is result})
    case_hashes = {}
    def save_case(identifier, facts):
        blob = json.dumps(facts, sort_keys=True, separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode()
        case_hashes[identifier] = "sha256:" + hashlib.sha256(blob).hexdigest()
    for case in common_suite["case_definitions"]():
        save_case(case["id"], common_suite["_execute"](case, common.Setting, common.Version))
    engineering = runpy.run_path(str(Path(__file__).with_name("generate_constants_engineering_oracle.py")))
    for case in engineering["case_definitions"]():
        save_case(case["id"], engineering["EXECUTORS"][case["executor"]](case["id"], constants, model))

    coefficients = {}
    for cls in (constants.Unit, constants.THERMAL):
        for name, member in cls.__members__.items():
            coefficients[f"{cls.__name__}.{name}"] = {"name": member.name, "value": member.value,
                                                     "type": type(member.value).__name__, "scaled": member * 12.5}
    directory = {name: getattr(constants.Directory, name).relative_to(upstream).as_posix()
                 for name in ("ENERGYPLUS_DIR", "IDD_DIR", "PROFILE_DIR")}
    py_package = {"name": constants.PackageInfo.NAME, "version": list(constants.PackageInfo.VERSION),
                  "required_python": list(constants.PackageInfo.REQUIRED_PYTHON)}
    # EnergyModel.to_idf installs process-wide IDD and appender hooks. Preserve the caller's exact state.
    producers = ((hvac.DemandBranchAppender, "run"), (hvac.EquipmentListAppender, "count_current_equipments"),
                 (hvac.SequentialLoadFractionController, "find_target_equipment_number"))
    descriptors = [(cls, attr, inspect.getattr_static(cls, attr)) for cls, attr in producers]
    loaded = imugi.IDD.loaded
    imugi.IDD.loaded = dict(loaded)
    try:
        terrain = []
        terrain_suite = runpy.run_path(str(Path(__file__).with_name("generate_dragon_model_terrain_oracle.py")))
        for case in terrain_suite["case_definitions"]():
            save_case(case["id"], terrain_suite["EXECUTORS"][case["executor"]](case["id"], model, case["symbol"]))
        for value in model.Terrain:
            built = model.EnergyModel("Terrain token", terrain=value).to_idf()["Building"][0]
            rendered = terrain_suite["_rendered_terrain_token"](built)
            terrain.append({"name": value.name, "value": value.value, "stored": built["Terrain"].value, "rendered": rendered})
        default = model.EnergyModel.create_default_idf()
        default_rows = []
        for typ, objects in default.items():
            for obj in objects:
                fields = list(obj.values())
                while fields and fields[-1] is None:
                    fields.pop()
                default_rows.append({"type": typ, "fields": [item.value if hasattr(item, "value") else item for item in fields]})
    finally:
        imugi.IDD.loaded = loaded
        for cls, attr, original in descriptors:
            setattr(cls, attr, original)
    selected = {
        common_path: set(common_suite["TARGET_SYMBOLS"]),
        constants_path: set(coefficients) | {"Unit", "THERMAL", "Directory", "Directory.ENERGYPLUS_DIR", "Directory.IDD_DIR",
                          "Directory.PROFILE_DIR", "PackageInfo", "PackageInfo.NAME", "PackageInfo.REQUIRED_PYTHON", "SpecialTag"},
        model_path: {"Terrain", "EnergyModel.create_default_idf"} | {f"Terrain.{row['name']}" for row in terrain},
    }
    symbols = {path: {e["symbol"]: e["symbol_hash"] for e in inventory["symbols"] if e["path"] == path and e["symbol"] in names}
               for path, names in selected.items()}
    return {"schema": "dragons.python-reference.idragon-fundamentals.v1", "upstream_commit": commit, "symbols": symbols,
            "versions": versions, "negative_components": list(common.Version(-1, 2)),
            "wide_components": list(common.Version(2147483648, 2)),
            "defaults": {"version": common.Setting.DEFAULT_EP_VERSION, "year": common.Setting.DEFAULT_YEAR},
            "coefficients": coefficients, "unit_iteration": [m.name for m in constants.Unit], "directories": directory,
            "package": py_package, "special_tags": list(constants.SpecialTag.__members__), "terrain": terrain,
            "default_rows": default_rows, "published_case_hashes": case_hashes}
