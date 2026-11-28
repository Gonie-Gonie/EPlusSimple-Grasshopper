"""Exercise the tracked Imugi implementation on the same schema inputs as the native parser."""

import hashlib
import json
from pathlib import Path
import runpy


DEFINITION_TEXT = (
    r"""Control:Example,
  \memo Control definition.
  \memo Second note.
  \unique-object
  \required-object
  \min-fields 2
  \obsolete Use New:Control
  \extensible:1
  \begin-extensible N1
  \format vertices
  \reference-class-name Controls
  A1, \field Name
      \type choice
      \note First note.
      \note Second note.
      \key On
      \key Off
      \required-field
      \retaincase
      \external-list NamedControls
      \reference ControlNames
      \reference-class-name ControlClasses
      \default On
  N1; \field Flow
      \type real
      \begin-extensible
      \minimum> 0
      \maximum< 10
      \default 1.25
      \units m3/s
      \ip-units ft3/s
      \autosizable
      \autocalculatable
      \deprecated
""",
    r"""Consumer:Example,
  \min-fields 1
  \extensible:1
  \format singleLine
  A1, \field Control
      \type object-list
      \object-list ControlNames
  N1; \field Value
      \type integer
      \unitsBasedOnField A1
      \minimum -2
      \maximum 2
      \begin-extensible
""",
)


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from idragon import imugi

    source_path = "src/idragon/imugi.py"
    source = upstream / source_path
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    expected_file = next(item for item in inventory["files"] if item["path"] == source_path)
    if (Path(imugi.__file__).resolve() != source.resolve() or inventory["upstream_commit"] != commit
            or "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest() != expected_file["content_hash"]):
        raise ValueError("Imugi oracle requires the inventoried source at the active commit.")
    suite = runpy.run_path(str(Path(__file__).with_name("generate_imugi_idd_definitions_core_oracle.py")))
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"]
               if item["path"] == source_path and item["symbol"] in suite["TARGET_SYMBOLS"]}
    if set(symbols) != set(suite["TARGET_SYMBOLS"]):
        raise ValueError("The active inventory changed the IDD field/object declaration set.")

    objs = [imugi.IddObject.from_text(text) for text in DEFINITION_TEXT]
    # This populates reverse references between fields in different objects.
    imugi.IDD(imugi.Version(26, 2, 0), *objs)
    fields = [field for obj in objs for field in obj.values()]
    values = {}
    for name in symbols:
        cls_name, _, member = name.partition(".")
        if not member or member.startswith("__") or member == "from_text":
            continue
        samples = fields if cls_name == "IddField" else objs
        values[name] = [getattr(instance, member) for instance in samples]

    fields_explicit = [imugi.IddField(name="Mode", key=["On", "Off"], default=value)
                       for value in ("On", "On", "Off")]
    objs_explicit = [imugi.IddObject(field, name="Example", index=["A1"]) for field in fields_explicit]
    constructors = {}
    for name, samples in (("IddField", fields_explicit), ("IddObject", objs_explicit)):
        first, same, different = samples
        constructors[name] = {
            "names": [item.name for item in samples], "defaults": [item.default for item in samples],
            "identity_equals": first == first, "same_values_equal": first == same,
            "different_values_equal": first == different,
        }
    field_text = r"\field Standalone" + "\n" + r"\default 7" + "\n"
    parsed = imugi.IddField.from_text(field_text)
    # These are the original review scenarios, freshly executed on the current Python source.
    historical_cases = suite["_execute_cases"](imugi)
    return {
        "schema": "dragons.python-reference.imugi-definitions.v1", "upstream_commit": commit,
        "source_sha256": expected_file["content_hash"], "symbols": symbols,
        "objects": list(DEFINITION_TEXT), "field_text": field_text,
        "standalone": {"name": parsed.name, "default": parsed.default},
        "constructors": constructors, "values": values,
        "scenario_facts": {case["id"]: {"symbols": case["target_symbols"], "python": historical_cases[case["id"]]}
                           for case in suite["case_definitions"]()},
    }
