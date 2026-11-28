"""Exercise the pinned hotfix against its package IDD and emit the official IDD sections for native replay."""

import gzip
import hashlib
import inspect
import json
from pathlib import Path
import pickle
import tempfile
from types import SimpleNamespace


def generate(repository: Path, upstream: Path, commit: str, idd_path: Path, output: Path) -> dict:
    import idragon.idd_capacity_hotfix as hotfix
    from idragon import imugi
    from idragon.dragon import hvac

    path = "src/idragon/idd_capacity_hotfix.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    real = Path(hotfix.__file__).resolve()
    if (inventory["upstream_commit"] != commit or real != (upstream / path).resolve()
            or next(x["content_hash"] for x in inventory["files"] if x["path"] == path)
            != "sha256:" + hashlib.sha256(real.read_bytes()).hexdigest()):
        raise ValueError("Capacity hotfix differs from the pinned module.")
    manifest = json.loads((repository / "resources/runtime/manifest.template.json").read_bytes())
    official = hashlib.sha256(idd_path.read_bytes()).hexdigest()
    if manifest["energyplus_idd_sha256"] != official:
        raise ValueError("Capacity qualification requires the pinned Energy+.idd.")
    text = idd_path.read_text(encoding="utf-8-sig")
    sections = []
    for name in (*hotfix.DEFAULT_CAPACITIES, "Version"):
        start = text.index("\n" + name + ",") + 1
        sections.append(text[start:text.index("\n\n", start)])
    excerpt = ("\n\n".join(sections) + "\n").encode()
    with (output / "idragon-capacity-profile.idd.gz").open("wb") as packed:
        with gzip.GzipFile(filename="", mode="wb", mtime=0, fileobj=packed) as target:
            target.write(excerpt)
    original = imugi.IDD.loaded
    imugi.IDD.loaded = {}
    descriptors = [(cls, name, inspect.getattr_static(cls, name)) for cls, name in (
        (hvac.DemandBranchAppender, "run"), (hvac.EquipmentListAppender, "count_current_equipments"),
        (hvac.SequentialLoadFractionController, "find_target_equipment_number"))]

    def rejection(call):
        try:
            call()
        except (ValueError, FileExistsError) as exc:
            return type(exc).__name__
        raise ValueError("Expected the original capacity operation to reject this input.")

    try:
        with tempfile.TemporaryDirectory(prefix="capacity-profile-") as directory:
            local = Path(directory) / "active.pickle"
            old = imugi.IDF(ensure_validity=False, create_required=False)
            active, receipts = hotfix.install(save_as=local, patch_equipment_helpers=False)
            profile = []
            for name, maximum in hotfix.DEFAULT_CAPACITIES.items():
                obj = active[name]
                r = receipts[name]
                profile.append({"object": name, "maximum": maximum, **r,
                                "first": obj.allowed_keys[r["start"]:r["start"]+r["width"]],
                                "last": obj.allowed_keys[-r["width"]:]})
            state = {"stale": rejection(lambda: hotfix.check_idf(old)),
                     "fresh": hotfix.check_idf(imugi.IDF(ensure_validity=False, create_required=False)),
                     "repeat_same": active is hotfix.ensure_installed(),
                     "same_profile": active is hotfix.ensure_installed(dict(hotfix.DEFAULT_CAPACITIES)),
                     "negative": rejection(lambda: hotfix.install({"BranchList": -1})),
                     "unknown": rejection(lambda: hotfix.install({"NotInTheSchema": 3})),
                     "fixed": rejection(lambda: hotfix.install({"Version": 4})),
                     "unchanged_after_rejection": active is imugi.IDD.load(active.version),
                     "refuse_overwrite": rejection(lambda: hotfix.install(save_as=local, patch_equipment_helpers=False))}
            plain = Path(directory) / "local-unmarked.pickle"
            with plain.open("wb") as stream:
                pickle.dump(["generated locally"], stream)
            state["reject_unmarked"] = rejection(lambda: hotfix.load_saved(plain))
            restored = hotfix.load_saved(local, patch_equipment_helpers=False)
            state["restored"] = restored._capacity_hotfix_profile
            state["active_after_load"] = restored is imugi.IDD.load(active.version)
            hotfix.patch_appenders()
            equipment = imugi.IdfObject("ZoneHVAC:EquipmentList", ["Equipment", "SequentialLoad"])
            count = hvac.EquipmentListAppender.count_current_equipments
            find = hvac.SequentialLoadFractionController.find_target_equipment_number
            before = count(equipment)
            for i in range(1, hotfix.DEFAULT_CAPACITIES["ZoneHVAC:EquipmentList"]+1):
                equipment[f"Zone Equipment {i} Name"] = f"Unit {i}"
            names = [f"Unit {n}" for n in (1, 40, 80)]
            appenders = {"empty": before, "full": count(equipment), "positions": {n: find(equipment,n) for n in names},
                         "missing": rejection(lambda: find(equipment, "missing"))}
            branch = imugi.IDF(ensure_validity=False, create_required=False)
            branch["BranchList"].append(["Branches"] + [f"Branch {n}" for n in range(1,1201)])
            branch["Connector:Splitter"].append(["Splitter", "Inlet", "Outlet"])
            branch["Connector:Mixer"].append(["Mixer", "Outlet", "Inlet"])
            source = SimpleNamespace(idf_demandbranchlistname="Branches", idf_demandsplittername="Splitter", idf_demandmixername="Mixer")
            appender = hvac.DemandBranchAppender(SimpleNamespace(source=source), None)
            initial = [[val for val in branch[typ][0].values() if val is not None]
                       for typ in ("BranchList","Connector:Splitter","Connector:Mixer")]
            appenders["full_branch"] = rejection(lambda: appender.run(branch))
            final = [[val for val in branch[typ][0].values() if val is not None]
                     for typ in ("BranchList","Connector:Splitter","Connector:Mixer")]
            appenders["unchanged"] = initial == final
            appenders["branch_count"] = len(final[0])-1
    finally:
        imugi.IDD.loaded = original
        for cls, name, descriptor in descriptors:
            setattr(cls, name, descriptor)
    symbols = {x["symbol"]: x["symbol_hash"] for x in inventory["symbols"] if x["path"] == path and x["symbol"] != "check_idf"}
    return {"schema": "dragons.python-reference.idragon-capacity.v1", "upstream_commit": commit, "symbols": {path: symbols},
            "official_idd_sha256": official, "excerpt_sha256": hashlib.sha256(excerpt).hexdigest(), "revision": hotfix.HOTFIX_REVISION,
            "capacities": profile, "installation": state, "appenders": appenders}
