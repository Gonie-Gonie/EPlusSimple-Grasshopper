"""Observe the tracked Imugi IDD, indexed dictionary and Python editing protocols."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import runpy
from tempfile import TemporaryDirectory
import warnings


def excluded_protocols(imugi):
    def building_list():
        doc = imugi.IDF("26.2", ensure_validity=False, create_required=False)
        buildings = doc["Building"]
        buildings.append(["Main"])
        buildings.append(["Annex"])
        return doc, buildings

    owner, buildings = building_list()
    copied = deepcopy(buildings[0])
    copied["Name"] = "Copy"
    projection = buildings.to_dataframe()
    with warnings.catch_warnings():
        linked = buildings.as_dataframe()
        with linked as entered:
            entered.iloc[0, 0] = "Edited"
            names_inside = list(buildings.names)
        names_after = list(buildings.names)
    _, buildings = building_list()
    popped = buildings.pop("Annex")
    owner, buildings = building_list()
    previous = buildings
    buildings.clear()
    def schema(version, name):
        return imugi.IDD(imugi.Version(version), imugi.IddObject(imugi.IddField(name=name), name="Item", index=["A1"]))
    left = schema("26.2.0", "A")
    return {
        "IDD.__eq__": {"different_versions_same_fields": left == schema("24.2.0", "A"),
                       "different_fields": left == schema("26.2.0", "B")},
        "IdfObject.__deepcopy__": {"independent": copied["Name"] == "Copy" and projection.iloc[0, 0] == "Main",
                                   "has_parent": copied.has_parent},
        "IdfObjectList.to_dataframe": {"names": projection["Name"].tolist(), "type": type(projection).__name__},
        "IdfObjectList.as_dataframe": {"type": type(linked).__name__, "is_linked": linked.linked is not None},
        "IdfObjectLinkedDataFrame": {"type": type(linked).__name__, "columns": list(linked.columns)},
        "IdfObjectLinkedDataFrame.__enter__": {"identity": entered is linked, "original_names_during_edit": names_inside},
        "IdfObjectLinkedDataFrame.__exit__": {"names_after_exit": names_after},
        "IdfObjectList.pop": {"name": popped["Name"], "has_parent": popped.has_parent},
        "IdfObjectList.clear": {"retained_external_list": len(previous), "new_document_list": len(owner["Building"])},
    }


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from idragon import imugi

    source_path = "src/idragon/imugi.py"
    source = upstream / source_path
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    expected = next(item["content_hash"] for item in inventory["files"] if item["path"] == source_path)
    if (Path(imugi.__file__).resolve() != source.resolve() or inventory["upstream_commit"] != commit
            or expected != "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()):
        raise ValueError("The active Imugi source must match the current inventory.")
    suite = runpy.run_path(str(Path(__file__).with_name("generate_imugi_idd_schema_static_core_oracle.py")))
    python_cases = suite["_execute_cases"](imugi)
    definitions = runpy.run_path(str(Path(__file__).with_name("generate_main_imugi_oracle.py")))["DEFINITION_TEXT"]
    text = "!IDD_Version 26.2.0\n\\group Example\n" + "\n".join(definitions)
    with TemporaryDirectory() as directory:
        work = Path(directory)
        (work / "Energy+.idd").write_text(text, encoding="utf8", newline="\n")
        schema = imugi.IDD.read_idd(str(work / "Energy+.idd"), verbose=False)
        version = tuple(schema.version)
        # Use only a pickle that this process created from the public test schema.
        old_directory, old_cache = imugi.Directory.IDD_DIR, imugi.IDD.loaded
        try:
            schema.to_pickle(str(work))
            imugi.Directory.IDD_DIR, imugi.IDD.loaded = str(work), {}
            first = imugi.IDD.load(version)
            second = imugi.IDD.load(version)
            cache = {"names": list(first.keys()), "versions": list(first.version), "same_cached_object": first is second}
        finally:
            imugi.Directory.IDD_DIR, imugi.IDD.loaded = old_directory, old_cache
        try:
            schema.referenced_map_obj
        except AttributeError as err:
            reverse = {"error": type(err).__name__, "property": err.name}
        else:
            reverse = {"map": dict(schema.referenced_map_obj)}
        indexed = imugi.StaticIndexedDict({"Alpha": "one", "Beta": "two"}, allowed_keys=["Alpha", "Beta"])
        vals = list(indexed.values())
        view = indexed.items()
        initial = list(view)
        reads = [indexed[0], indexed[1], indexed[-1], indexed["aLpHa"]]
        indexed["aLPHa"] = "updated"
        lookups = {"keys": list(indexed.keys()), "values_before": vals, "items_before": initial,
                   "items_after": list(view), "read_values": reads, "allowed_keys": list(indexed.allowed_keys)}
        choice = imugi.IddField(name="Mode", type="choice", key=["On", "Off"])
        group = imugi.IddObject(choice, name="Sample", index=["A1"])
        detached = imugi.IdfObjectList(group, None, as_containor=True, ensure_validity=False)
        detached.append(imugi.IdfObject(group, None, ["On"], ensure_validity=False))
        bad_schema = work / "missing-version.idd"
        bad_schema.write_text("Sample,\n A1; \\field Name\n", encoding="utf8", newline="\n")
        errors = {}
        for error_type, operation in (
            (imugi.InvalidFieldValue, lambda: imugi.IdfObject.check_field_validity("Maybe", choice, ["On", "Off"])),
            (imugi.InvalidParentManagement, lambda: detached.pop(0)),
            (imugi.VersionIdentificationError, lambda: imugi.IDD.read_idd(str(bad_schema), verbose=False)),
        ):
            try:
                operation()
            except error_type as err:
                errors[error_type.__name__] = {"type": type(err).__name__, "message": str(err)}
            else:
                raise ValueError(f"Expected {error_type.__name__} for the invalid review case.")
    excluded = excluded_protocols(imugi)
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"] if item["path"] == source_path
               and item["symbol"] in set(suite["TARGET_SYMBOLS"]) | set(excluded)}
    return {
        "schema": "dragons.python-reference.imugi-schema.v1", "upstream_commit": commit, "source_sha256": expected,
        "symbols": symbols, "idd": text, "version": list(version), "names": list(schema.keys()),
        "required_objects": schema.required_objects, "reference_map_obj": dict(schema.reference_map_obj),
        "reference_map_cls": dict(schema.reference_map_cls), "referenced_map_obj": reverse,
        "cache": cache, "indexed": lookups, "errors": errors, "excluded_protocols": excluded,
        "scenarios": {case["id"]: {"symbols": case["target_symbols"], "python": python_cases[case["id"]]}
                      for case in suite["case_definitions"]()},
    }
