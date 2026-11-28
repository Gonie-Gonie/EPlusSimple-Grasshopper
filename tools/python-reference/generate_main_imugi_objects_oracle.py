"""Run the original object/list scenarios on the active module and the current EnergyPlus IDD."""

import hashlib
import json
from pathlib import Path
import runpy
import tempfile


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from idragon import imugi

    path = "src/idragon/imugi.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    source_hash = next(item["content_hash"] for item in inventory["files"] if item["path"] == path)
    if (inventory["upstream_commit"] != commit or Path(imugi.__file__).resolve() != (upstream / path).resolve()
            or source_hash != "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()):
        raise ValueError("The active Imugi module differs from the declared upstream source.")
    cases = {}
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)
        for family in ("imugi_idf_object_core", "imugi_idf_object_list_core"):
            suite = runpy.run_path(str(Path(__file__).with_name(f"generate_{family}_oracle.py")))
            if family == "imugi_idf_object_core":
                observed = suite["_execute_cases"](imugi, work)
                definitions = suite["case_definitions"]()
            else:
                observed = suite["_execute"](imugi)
                definitions = suite["definitions"]()
            for case in definitions:
                cases[case["id"]] = {"symbols": case["target_symbols"], "python": observed[case["id"]]}
        source = work / "example.idf"
        template = "Version,26.2;\nZone,Main,30;\nZone,Annex,60;\n"
        source.write_text(template, encoding="utf8", newline="\n")
        doc = imugi.IDF.read_idf(str(source), ensure_validity=False)
        unnamed = imugi.IDF(ensure_validity=False, create_required=False)
        target = work / "written.idf"
        doc.write(str(target))
        written = target.read_text(encoding="utf-8")
        roundtrip = imugi.IDF.read_idf(str(target), ensure_validity=False)
        def zone_rows(d):
            return [[obj["Name"], obj["Direction of Relative North"]] for obj in d["Zone"]]
        state = {"input": template, "default_version": list(unnamed.version), "empty_count": len(unnamed),
                 "schema_version": list(unnamed.idd.version), "names_and_angles": zone_rows(doc),
                 "roundtrip": zone_rows(roundtrip), "rendered_body": str(doc),
                 "written_has_runtime_header": "! at " in written,
                 "automatic_filenames_distinct": doc.default_filename != doc.default_filename}
        old_tmp = tempfile.tempdir
        try:
            tempfile.tempdir = str(work)
            try:
                doc.run(str(work / "weather.epw"), ep_dir=str(work / "missing-runtime"), verbose=False)
            except FileNotFoundError as error:
                state["missing_runtime"] = {"type": type(error).__name__, "file": Path(error.filename).name}
            else:
                raise ValueError("The run unexpectedly accepted a missing runtime.")
        finally:
            tempfile.tempdir = old_tmp
        obj_suite = runpy.run_path(str(Path(__file__).with_name("generate_imugi_idf_object_core_oracle.py")))
        definition = obj_suite["_custom_idd"](imugi)
        rows = imugi.IdfObjectList(definition, None, ensure_validity=False)
        rows.append(["First", "On", 1.0])
        rows.insert(0, {"Name": "Zero", "Mode": "Off", "Size": 0.0})
        rows[1] = ["Second", "On", 2.0]
        indexed = rows[1]
        attached = {"named": rows["Second"]["Name"], "names": rows.names, "fields": rows.fieldnames(),
                    "has_parent": indexed.has_parent, "is_owner": indexed.parent is rows,
                    "has_document": indexed.grandparent is not None, "schema_identity": indexed.idd is rows.idd}
        before = rows.get_fields("Mode")
        rows.set_fields("Mode", "On")
        grouped = {"before": before, "after": rows.get_fields("Mode"), "first_fields": list(rows[0].values()),
                   "rendered": str(rows), "valid_return": rows.check_validity()}
        copied = list(rows.names)
        wwr = rows.set_wwr(0.4)
        grouped["wwr"] = {"result": wwr, "names_preserved": rows.names == copied, "fields_after": list(rows[0].values())}
    claimed = {s for case in cases.values() for s in case["symbols"]} - {"IDF.read_idf", "IDF.append", "IdfObjectList.append"}
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"] if item["path"] == path and item["symbol"] in claimed}
    return {"schema": "dragons.python-reference.imugi-objects.v1", "upstream_commit": commit, "source_sha256": source_hash,
            "symbols": symbols, "document": state, "attached": attached, "grouped": grouped, "scenarios": cases}
