"""Run the public IDF append and file parser across named and unnamed duplicate inputs."""

import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from idragon import imugi

    path = "src/idragon/imugi.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    sha = next(item["content_hash"] for item in inventory["files"] if item["path"] == path)
    if (inventory["upstream_commit"] != commit or Path(imugi.__file__).resolve() != (upstream / path).resolve()
            or sha != "sha256:" + hashlib.sha256((upstream / path).read_bytes()).hexdigest()):
        raise ValueError("The active Imugi module differs from the declared upstream source.")
    targets = {"IDF.append", "IdfObjectList.append", "IDF.read_idf"}
    symbols = {e["symbol"]: e["symbol_hash"] for e in inventory["symbols"] if e["path"] == path and e["symbol"] in targets}
    cases = []
    for kind, inputs in (
        ("Zone", [["Main", 0], ["Main", 30], ["MAIN", 60], ["Annex", 90]]),
        ("Version", [["26.2"], ["26.2"]]),
    ):
        for route in ("document", "allow_duplicates", "collection", "parse"):
            doc = imugi.IDF((26, 2, 0), ensure_validity=False, create_required=False)
            text = "Version,26.2;\n" if kind == "Zone" else ""
            text += "".join(kind + "," + ",".join(str(v) for v in fields) + ";\n" for fields in inputs)
            if route == "parse":
                with TemporaryDirectory() as temp:
                    file = Path(temp) / "duplicates.idf"
                    file.write_text(text, encoding="utf-8", newline="\n")
                    doc = imugi.IDF.read_idf(str(file), ensure_validity=False, encoding="utf-8")
            else:
                for fields in inputs:
                    obj = imugi.IdfObject(kind, fields, version=(26, 2, 0), ensure_validity=False)
                    if route == "document":
                        doc.append(obj)
                    elif route == "allow_duplicates":
                        doc.append(obj, ignore_duplicated=False)
                    else:
                        doc[kind].append(obj)
            cases.append({"kind": kind, "route": route, "inputs": inputs, "idf": text,
                          "result": [[obj[index] for index in range(len(inputs[0]))] for obj in doc[kind]]})
    return {"schema": "dragons.python-reference.imugi-append.v1", "upstream_commit": commit,
            "source_sha256": sha, "symbols": symbols, "cases": cases}
