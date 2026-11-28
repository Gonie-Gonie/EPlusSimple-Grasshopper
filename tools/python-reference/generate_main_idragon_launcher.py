"""Observe the active launcher's actual file readers, monthly projections and runtime dispatch."""

import calendar
import hashlib
import json
from pathlib import Path
import runpy
import tempfile


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from idragon import launcher

    path = "src/idragon/launcher.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    real = Path(launcher.__file__).resolve()
    digest = "sha256:" + hashlib.sha256(real.read_bytes()).hexdigest()
    if inventory["upstream_commit"] != commit or real != (upstream / path).resolve() or digest != next(
        item["content_hash"] for item in inventory["files"] if item["path"] == path
    ):
        raise ValueError("Loaded launcher does not match the active upstream pin.")
    result_type = launcher.EnergyPlusResult
    sources = {"eplusout.audit": "Count= 1\nCount= 3\nScale= 1.25\n",
               "eplusout.err": "** Warning ** First\n** Severe ** Second\n** Fatal ** Third\nElapsed Time=1hr 2min 3.25sec\n",
               "eplusout.bnd": "! <Node>,<Number>,<Name>\nNode,7,Supply\nNode,8\n"}
    heating, cooling = "EPS_DEMAND_HEATING [kWh]", "EPS_DEMAND_COOLING [kWh]"
    report = "EPS_DEMAND_MONTHLY"
    months = list(calendar.month_name)[1:]
    variants = {}
    for kind in ("valid", "missing_month", "missing_column", "duplicate_month", "duplicate_unused_label",
                 "duplicate_unused_column", "nonfinite", "nonnumeric", "negative", "other_report", "empty", "absent"):
        if kind in ("empty", "absent"):
            variants[kind] = "" if kind == "empty" else None
            continue
        headers = [heating, "unused" if kind == "missing_column" else cooling, "UNUSED_COLUMN"]
        if kind == "duplicate_unused_column":
            headers.append(" unused_column ")
        rows = [[month, str(i*1.25), str(100-i), "-4"] for i, month in enumerate(months, 1)]
        if kind == "missing_month":
            rows.pop(4)
        if kind == "duplicate_month":
            rows.append([" february ", "1", "2", "0"])
        if kind == "duplicate_unused_label":
            rows.extend([["Total", "1", "2", "0"], ["TOTAL", "3", "4", "0"]])
        if kind == "duplicate_unused_column":
            for row in rows:
                row.append("0")
        if kind in ("nonfinite", "nonnumeric", "negative"):
            rows[3][1] = {"nonfinite": "inf", "nonnumeric": "none", "negative": "-1"}[kind]
        name = "OTHER" if kind == "other_report" else report
        body = "\n".join("," + ",".join(row) for row in reversed(rows))
        variants[kind] = f"\nREPORT:,{name}\nFOR:,Meter\nCustom Monthly Report\n\n,," + ",".join(headers) + "\n" + body + "\n\n"

    def outcome(call):
        try:
            data = call()
        except (ValueError, KeyError) as exc:
            return {"error": type(exc).__name__}
        return {"values": {k: list(data[k]) for k in data}, "index": list(data.index), "attrs": dict(data.attrs)}

    cases = []
    with tempfile.TemporaryDirectory(prefix="idragon-launcher-") as directory:
        root = Path(directory)
        for filename, body in sources.items():
            (root / filename).write_text(body, encoding="utf8")
        for name, body in variants.items():
            csv = root / "eplustbl.csv"
            if body is not None:
                csv.write_text(body, encoding="utf8")
            instance = result_type(str(csv)) if body is not None else result_type()
            queries = []
            for title, columns in (("normal", {"cold": cooling.lower(), "warm": "  "+heating+"  "}),
                                    ("empty", {}), ("same_column", {"warm": heating, "also_warm": heating})):
                if title == "same_column" and name != "valid":
                    continue
                queries.append({"id": title, "columns": columns, "outcome": outcome(
                    lambda: instance.get_monthly_table("  eps_demand_monthly  ", columns))})
            cases.append({"id": name, "csv": body, "queries": queries, "demand": {
                str(n): outcome(lambda: instance.get_demand_monthly(expected_system_count=n)) for n in (-1, 0, 2)}})
        (root / "eplustbl.csv").write_text(variants["valid"], encoding="utf8")
        parsed = result_type(*(str(root / name) for name in [*sources, "eplustbl.csv"]))
        facts = {"audit": parsed.audit, "elapsed": parsed.time, "errors": parsed.err.to_dict("records"),
                 "columns": list(parsed.bnd["Node"].columns), "rows": parsed.bnd["Node"].values.tolist(),
                 "table_names": list(parsed.tbl), "default": vars(result_type()), "formats": {}}
        for name in ("html", "xml"):
            filename = root / ("eplustbl." + name)
            filename.write_text("<report/>", encoding="utf8")
            try:
                result_type(str(filename))
            except UnboundLocalError as exc:
                facts["formats"][name] = type(exc).__name__
            else:
                raise ValueError(f"Review newly supported {name} output.")
    runtime_suite = runpy.run_path(str(Path(__file__).with_name("generate_launcher_runtime_oracle.py")))
    runtime = []
    for case in runtime_suite["case_definitions"]():
        facts_native = runtime_suite["EXECUTORS"][case["executor"]](case["id"], launcher)
        runtime.append({"id": case["id"], "symbol": case["symbol"], "facts": facts_native})
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"] if item["path"] == path}
    return {"schema": "dragons.python-reference.idragon-launcher.v1", "upstream_commit": commit,
            "symbols": {path: symbols}, "monthly": cases, "files": sources, "parser": facts,
            "extensions": list(result_type.SUPPORTED_EXTENSIONS), "runtime": runtime}
