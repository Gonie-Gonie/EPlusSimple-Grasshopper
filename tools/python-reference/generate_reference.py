"""Generate deterministic behavioral fixtures from the pinned Python source."""

from __future__ import annotations

import argparse
import hashlib
import importlib.metadata
import json
import os
import re
import runpy
import subprocess
import sys
from datetime import datetime, timedelta
from pathlib import Path
from typing import Any


SCHEMA_PREFIX = "dragons.python-reference"
REQUIRED_PYTHON = (3, 12, 7)
DEPENDENCIES = (
    "colorama",
    "et_xmlfile",
    "numpy",
    "openpyxl",
    "pandas",
    "python-dateutil",
    "pytz",
    "six",
    "tqdm",
    "tzdata",
)
RUNTIME_ADDRESS_PATTERN = re.compile(r"0x[0-9a-fA-F]{7,16}")
# Keep quoted field delimiters inside the field and leave IDF comments intact.
IDF_FIELD_OR_COMMENT = re.compile(r'![^\r\n]*|(?:[^",;!]|"(?:[^"]|"")*")+')


def parse_arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--lock", type=Path, required=True)
    parser.add_argument("--idd", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    return parser.parse_args()


def write_text(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")


def write_json(path: Path, value: Any) -> None:
    text = json.dumps(
        value,
        ensure_ascii=False,
        allow_nan=False,
        indent=2,
        sort_keys=False,
    )
    write_text(path, text + "\n")


def sha256_bytes(value: bytes) -> str:
    return hashlib.sha256(value).hexdigest()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def verify_ported_data(repository: Path, upstream: Path, lock: dict[str, Any]) -> None:
    manifest = json.loads((repository / "upstream/data-hashes.json").read_text(encoding="utf-8"))
    if manifest["upstream_commit"] != lock["commit"]:
        raise ValueError("Packaged data and source pin refer to different commits")
    data_root = repository / "data/simple-dragon"
    sources = {
        "src/epsimple/_data/" + csv.relative_to(data_root).as_posix(): csv
        for csv in data_root.rglob("*.csv")
    }
    fixture_root = repository / "fixtures/simple-dragon" / lock["modules"]["epsimple"]["version"]
    sources.update({
        source: fixture_root / Path(source).relative_to("examples")
        for source in lock["fixtures"].values()
    })
    if sources.keys() != manifest["files"].keys():
        raise ValueError("Packaged CSV and fixture paths differ from the data manifest")
    for source, copied in sources.items():
        expected = manifest["files"][source]
        if sha256_file(upstream / source) != expected or sha256_file(copied) != expected:
            raise ValueError(f"Upstream or packaged bytes differ for {source}")


def canonical_key(value: Any) -> str:
    return json.dumps(value, ensure_ascii=False, allow_nan=False, sort_keys=True)


def canonical_items_sha256(items: list[dict[str, Any]]) -> str:
    return sha256_bytes(
        "\n".join(canonical_key(item) for item in items).encode("utf-8")
    )


def summarize_surface_construction(value: Any) -> dict[str, Any]:
    return {
        "name": value.name,
        "u_value": value.get_U(),
        "layers": [
            {
                "material": material.name,
                "thickness": thickness,
            }
            for material, thickness in value.layers
        ],
    }


def generate_database_query_oracle(
    upstream_commit: str,
    surface_construction_type: Any,
    fenestration_construction_type: Any,
    surface_types: Any,
    boundary_conditions: Any,
    address_weather_table: Any,
    climate_table: Any,
    address_to_weather: Any,
) -> dict[str, Any]:
    regulation_dates = sorted(surface_construction_type.REGULATION_DATES)
    climates = sorted({key[4] for key in surface_construction_type._DB})
    housing_values = (False, True)
    radiant_values = (False, True)
    surface_type_values = list(surface_types)
    boundary_condition_values = list(boundary_conditions)

    surface_queries: list[dict[str, Any]] = []
    for vintage in regulation_dates:
        # A regulation date only applies to the climate zones defined for that date.
        vintage_climates = sorted({
            key[4] for key in surface_construction_type._DB
            if key[0] == vintage.strftime("%Y%m%d")
        })
        for climate in vintage_climates:
            for is_multifamily_housing in housing_values:
                for surface_type in surface_type_values:
                    for boundary_condition in boundary_condition_values:
                        for is_radiant_floor in radiant_values:
                            result = surface_construction_type.get_regulated_construction(
                                vintage,
                                surface_type,
                                boundary_condition,
                                climate,
                                is_radiant_floor=is_radiant_floor,
                                is_multifamily_housing=is_multifamily_housing,
                            )
                            surface_queries.append(
                                {
                                    "vintage": vintage.strftime("%Y-%m-%d"),
                                    "climate": climate,
                                    "is_multifamily_housing": is_multifamily_housing,
                                    "surface_type": surface_type.value,
                                    "boundary_condition": boundary_condition.value,
                                    "is_radiant_floor": is_radiant_floor,
                                    "result": summarize_surface_construction(result),
                                }
                            )

    fenestration_queries: list[dict[str, Any]] = []
    for key in fenestration_construction_type._DB.keys():
        result = fenestration_construction_type.get_DB(key)
        fenestration_queries.append(
            {
                "key": {
                    "window_count": key[0],
                    "low_e_glass": key[1],
                    "argon": key[2],
                    "thermal_break": key[3],
                    "frame": key[4],
                    "cavity": key[5],
                },
                "result": {
                    "name": result.name,
                    "u_value": result.u,
                    "solar_heat_gain_coefficient": result.g,
                    "is_transparent": result.is_transparent,
                },
            }
        )

    weather_metadata: list[dict[str, Any]] = []
    for administrative_area, row in address_weather_table.iterrows():
        weather_metadata.append(
            {
                "administrative_area": administrative_area,
                "legal_district_code": str(row["법정동코드"]),
                "terrain": row["terrain"],
                "administrative_latitude": float(row["행정구역위도"]),
                "administrative_longitude": float(row["행정구역경도"]),
                "weather_location": row["기상지역명"],
                "weather_location_type": row["기상지역유형"],
                "weather_latitude": float(row["기상지역위도"]),
                "weather_longitude": float(row["기상지역경도"]),
                "epw_file_name": row["EPW파일명"],
            }
        )

    climate_effective_dates = sorted(
        datetime.strptime(str(value), "%Y%m%d") for value in climate_table.columns if str(value).isdigit()
    )
    earliest_climate_date = climate_effective_dates[0]
    boundary_vintages = sorted(
        {
            effective_date + timedelta(days=offset)
            for effective_date in climate_effective_dates
            for offset in (-1, 0, 1)
            if effective_date + timedelta(days=offset) >= earliest_climate_date
        }
    )
    weather_queries: list[dict[str, Any]] = []
    for metadata in weather_metadata:
        administrative_area = metadata["administrative_area"]
        for vintage in boundary_vintages:
            terrain, climate, current_climate, weather_location, weather_filepath = address_to_weather(
                administrative_area,
                vintage,
            )
            effective_date = max(
                candidate for candidate in climate_effective_dates if candidate <= vintage
            )
            weather_queries.append(
                {
                    "administrative_area": administrative_area,
                    "vintage": vintage.strftime("%Y-%m-%d"),
                    "climate_effective_date": effective_date.strftime("%Y-%m-%d"),
                    "terrain": terrain,
                    "climate_region": climate,
                    "current_climate_region": current_climate,
                    "weather_location": weather_location,
                    "epw_file_name": weather_filepath.name,
                }
            )

    return {
        "schema": f"{SCHEMA_PREFIX}.database-query-oracle.v1",
        "upstream_commit": upstream_commit,
        "surface": {
            "regulation_dates": [value.strftime("%Y-%m-%d") for value in regulation_dates],
            "climates": climates,
            "housing_values": list(housing_values),
            "surface_types": [value.value for value in surface_type_values],
            "boundary_conditions": [value.value for value in boundary_condition_values],
            "radiant_values": list(radiant_values),
            "query_count": len(surface_queries),
            "unique_result_count": len(
                {query["result"]["name"] for query in surface_queries}
            ),
            "queries_sha256": canonical_items_sha256(surface_queries),
            "queries": surface_queries,
        },
        "fenestration": {
            "query_count": len(fenestration_queries),
            "queries_sha256": canonical_items_sha256(fenestration_queries),
            "queries": fenestration_queries,
        },
        "weather": {
            "metadata_count": len(weather_metadata),
            "metadata_sha256": canonical_items_sha256(weather_metadata),
            "metadata": weather_metadata,
            "climate_effective_dates": [
                value.strftime("%Y-%m-%d") for value in climate_effective_dates
            ],
            "boundary_vintages": [
                value.strftime("%Y-%m-%d") for value in boundary_vintages
            ],
            "query_count": len(weather_queries),
            "queries_sha256": canonical_items_sha256(weather_queries),
            "queries": weather_queries,
        },
    }


def canonicalize_runtime_addresses(text: str) -> tuple[str, int]:
    replacements: dict[tuple[str, str], str] = {}

    def normalize_field(match: re.Match[str]) -> str:
        field = match.group()
        if field.startswith("!") or not RUNTIME_ADDRESS_PATTERN.search(field):
            return field
        value = field.strip()
        if value.startswith('"') and value.endswith('"'):
            value = value[1:-1].replace('""', '"')
        template = RUNTIME_ADDRESS_PATTERN.sub("0xAUTO", " ".join(value.split()).casefold())

        def replace_address(address: re.Match[str]) -> str:
            # Python may reuse an address after a temporary schedule is freed.
            # EnergyPlus links definitions and references by the whole field name.
            key = (template, address.group().casefold())
            if key not in replacements:
                replacements[key] = f"0xAUTO{len(replacements):04d}"
            return replacements[key]

        return RUNTIME_ADDRESS_PATTERN.sub(replace_address, field)

    normalized = IDF_FIELD_OR_COMMENT.sub(normalize_field, text)
    return normalized, len(replacements)


def enum_value(value: Any) -> Any:
    return getattr(value, "value", value)


def optional_attribute(value: Any, name: str) -> Any:
    return getattr(value, name, None)


def summarize_fenestration(value: Any) -> dict[str, Any]:
    construction = value.construction
    return {
        "id": value.ID,
        "name": value.name,
        "area": value.area,
        "construction_id": construction.ID,
        "construction_name": construction.name,
        "blind": None if optional_attribute(value, "blind") is None else type(value.blind).__name__,
    }


def summarize_surface(value: Any) -> dict[str, Any]:
    construction = value.construction
    return {
        "id": value.ID,
        "name": value.name,
        "area": value.area,
        "azimuth": value.azimuth,
        "surface_type": enum_value(value.type),
        "boundary_condition": enum_value(value.boundary),
        "adjacent_zone_id": None if value.adjacent_zone is None else value.adjacent_zone.ID,
        "construction_id": construction.ID,
        "construction_name": optional_attribute(construction, "name"),
        "construction_type": type(construction).__name__,
        "reflectance": value.reflectance,
        "fenestrations": [summarize_fenestration(item) for item in value.fenestrations],
    }


def summarize_system(value: Any) -> dict[str, Any]:
    return {
        "id": value.ID,
        "name": optional_attribute(value, "name"),
        "type": type(value).__name__,
    }


def summarize_model(model: Any, fixture_sha256: str) -> dict[str, Any]:
    zones = []
    for zone in model.zone:
        zones.append(
            {
                "id": zone.ID,
                "name": zone.name,
                "area": zone.area,
                "height": zone.height,
                "infiltration": zone.infiltration,
                "light_density": zone.light_density,
                "profile_id": zone.profile.ID,
                "profile_name": zone.profile.name,
                "surfaces": [summarize_surface(item) for item in zone.surface],
                "supply_systems": [summarize_system(item) for item in zone.supply_systems],
                "ventilation_systems": [summarize_system(item) for item in zone.ventilation_systems],
            }
        )

    return {
        "schema": f"{SCHEMA_PREFIX}.model-summary.v1",
        "fixture_sha256": fixture_sha256,
        "name": model.name,
        "address": model.address,
        "vintage": model.vintage.isoformat(),
        "is_multifamily_housing": model.is_multifamlily_housing,
        "north_axis": model.north_axis,
        "terrain": model.terrain,
        "vintage_climate": model.vintage_climate,
        "current_climate": model.current_climate,
        "weather": model.weather,
        "area": model.area,
        "zones": zones,
        "source_systems": [summarize_system(item) for item in model.source_system],
        "photovoltaic_systems": [summarize_system(item) for item in model.pv],
    }


def write_model_idf(output: Path, name: str, idf: Any) -> None:
    canonical_idf, normalized_address_count = canonicalize_runtime_addresses(str(idf))
    if not canonical_idf.endswith("\n"):
        canonical_idf += "\n"
    idf_path = output / f"{name}.idf"
    write_text(idf_path, canonical_idf)

    object_counts = {
        name: len(values) for name, values in idf.items() if len(values) > 0
    }
    write_json(
        output / f"{name}.idf-summary.json",
        {
            "schema": f"{SCHEMA_PREFIX}.idf-summary.v1",
            "energyplus_version": str(idf.version),
            "total_object_count": len(idf),
            "populated_object_type_count": len(object_counts),
            "object_counts": object_counts,
            "canonical_idf_sha256": sha256_file(idf_path),
            "canonical_idf_bytes": idf_path.stat().st_size,
            "normalized_runtime_address_count": normalized_address_count,
            "normalization": "first-occurrence address mapping to 0xAUTO#### within each complete IDF field template",
        },
    )


def git_commit(root: Path) -> str:
    result = subprocess.run(
        ["git", "-C", str(root), "rev-parse", "HEAD"],
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
    )
    return result.stdout.strip()


def epsimple_constants(repository: Path, upstream: Path, commit: str) -> dict[str, Any]:
    from epsimple import constants

    path = "src/epsimple/constants.py"
    source = (upstream / path).resolve()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    source_hash = "sha256:" + sha256_file(source)
    file_entry = next(item for item in inventory["files"] if item["path"] == path)
    if (Path(constants.__file__).resolve() != source or file_entry["content_hash"] != source_hash
            or inventory["upstream_commit"] != commit):
        raise ValueError("The imported constants module does not match the active upstream inventory.")

    numeric = {}
    tokens = {}
    for cls in (constants.Unit, constants.ConvectionHeatTransfer, constants.Site2Source,
                constants.Site2CO2, constants.Site2Cost):
        # __members__ also visits aliases such as Unit.W_TO_KW and Site2Source.BIOMASS.
        for name, member in cls.__members__.items():
            numeric[f"{cls.__name__}.{name}"] = {
                "value": member.value, "value_type": type(member.value).__name__,
                "canonical_name": member.name,
            }
    formats = ("", "ZONE", "한글:Δ", " ")
    names = set(numeric)
    for cls in (constants.AUTOID_PREFIX, constants.SpecialTag):
        for name, member in cls.__members__.items():
            symbol = f"{cls.__name__}.{name}"
            tokens[symbol] = {
                "value": member.value, "value_type": type(member.value).__name__,
                "name": member.name, "text": str(member),
                "formats": {spec: format(member, spec) for spec in formats},
            }
            names.add(symbol)
        names.update((f"{cls.__name__}.__str__", f"{cls.__name__}.__format__"))
    hashes = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"]
              if item["path"] == path and item["symbol"] in names}
    if hashes.keys() != names:
        raise ValueError("A constant or formatting method is missing from the upstream inventory.")
    return {"schema": "dragons.python-reference.epsimple-constant-values.v1", "upstream_commit": commit,
            "source_sha256": source_hash, "symbols": hashes, "numeric": numeric, "tokens": tokens}


def day_schedule_metrics(repository: Path, upstream: Path, commit: str) -> dict[str, Any]:
    from idragon.dragon import profile

    source_path = "src/idragon/dragon/profile.py"
    source = (upstream / source_path).resolve()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    source_hash = "sha256:" + sha256_file(source)
    file_entry = next(item for item in inventory["files"] if item["path"] == source_path)
    if (Path(profile.__file__).resolve() != source or file_entry["content_hash"] != source_hash
            or inventory["upstream_commit"] != commit):
        raise ValueError("DaySchedule was not imported from the inventoried upstream module.")

    # Reuse the published regression inputs. Compute every expected value on the current pin.
    vectors = json.loads((
        repository / "fixtures/reference/python-0.7.0/day-schedule-metrics-oracle.json"
    ).read_bytes())["cases"]
    metrics = ("average", "has_nonzero", "has_positive", "integral", "is_constant",
               "max", "min", "nonzero_hours", "positive_average", "positive_hours")
    probe = profile.DaySchedule("grid", type=profile.ScheduleType.REAL)
    grid = {name: getattr(probe, name) for name in ("DATA_INTERVAL", "fixed_length", "step_in_hours")}
    names = {"DaySchedule." + name for name in (*grid, *metrics)}
    symbols = {item["symbol"]: item["symbol_hash"] for item in inventory["symbols"]
               if item["path"] == source_path and item["symbol"] in names}
    if symbols.keys() != names:
        raise ValueError("A DaySchedule metric is missing from the upstream inventory.")
    cases = []
    for vector in vectors:
        schedule = profile.DaySchedule(vector["id"], vector["values"], type=profile.ScheduleType.REAL)
        cases.append({"id": vector["id"], "values": vector["values"],
                      "metrics": {name: getattr(schedule, name) for name in metrics}})
    return {
        "schema": "dragons.python-reference.day-schedule-metrics.v1",
        "upstream_commit": commit,
        "source_path": source_path,
        "source_sha256": source_hash,
        "symbols": symbols,
        "grid": grid,
        "cases": cases,
    }


def exterior_floor_average(repository: Path, upstream: Path, lock: dict[str, Any]) -> dict[str, Any]:
    from epsimple.core import GreenRetrofitModel, SurfaceConstruction
    from epsimple.core import model as model_module
    from epsimple.core.model import CurrentConstruction, VintageConstruction

    symbol = "GreenRetrofitModel.averaged_exteriorfloor_Uvalue"
    module_path = "src/epsimple/core/model.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    source = upstream / module_path
    file = next(item for item in inventory["files"] if item["path"] == module_path)
    if (Path(model_module.__file__).resolve() != source or inventory["upstream_commit"] != lock["commit"]
            or "sha256:" + sha256_file(source) != file["content_hash"]):
        raise ValueError("Exterior floor average must run from the pinned model source.")
    entry = next(item for item in inventory["symbols"] if item["path"] == module_path and item["symbol"] == symbol)
    grm = "fixtures/compatibility/0.8.1/two-zone-one-sided-adjacency-shared-hp.grm"
    checked_date = datetime.fromisoformat(lock["checked_at"])
    cases = []
    for construction in ("explicit", "vintage_regulation", "current_regulation"):
        model = GreenRetrofitModel.from_grjson(str(repository / grm))
        west, east = model.exteriorfloors
        west.area = 15.0
        if construction == "explicit":
            west_u = west.construction.get_U()
        else:
            current = construction == "current_regulation"
            west.construction = CurrentConstruction() if current else VintageConstruction()
            west_u = SurfaceConstruction.get_regulated_construction(
                checked_date if current else model.vintage, west.type, west.boundary,
                model.current_climate if current else model.vintage_climate,
                is_multifamily_housing=model.is_multifamlily_housing,
            ).get_U()
        east_u = east.construction.get_U()
        cases.append({
            "west_construction": construction, "west_area": west.area, "east_area": east.area,
            "west_u": west_u, "east_u": east_u,
            "weighted_u": (west.area * west_u + east.area * east_u) / (west.area + east.area),
            "public_property": {"value": model.averaged_exteriorfloor_Uvalue},
        })
    return {
        "schema": "dragons.python-reference.exterior-floor-average.v1", "upstream_commit": lock["commit"],
        "symbol": symbol, "symbol_sha256": entry["symbol_hash"], "source_sha256": file["content_hash"],
        "grm": grm, "grm_sha256": sha256_file(repository / grm), "west_floor_id": west.ID, "east_floor_id": east.ID,
        "checked_date": lock["checked_at"], "cases": cases,
    }


def write_idf_capacity_cases(repository: Path, upstream: Path, commit: str, idd_path: Path, output: Path) -> None:
    import gzip
    from idragon.idd_capacity_hotfix import CapacityError, DEFAULT_CAPACITIES, check_idf, install
    from idragon.imugi import IDF

    source_path = "src/idragon/idd_capacity_hotfix.py"
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    source = upstream / source_path
    source_entry = next(entry for entry in inventory["files"] if entry["path"] == source_path)
    if (Path(sys.modules[check_idf.__module__].__file__).resolve() != source or inventory["upstream_commit"] != commit
            or "sha256:" + sha256_file(source) != source_entry["content_hash"]):
        raise ValueError("Capacity validation must use the inventoried Python source.")
    symbol = next(entry for entry in inventory["symbols"] if entry["path"] == source_path and entry["symbol"] == "check_idf")
    runtime = json.loads((repository / "resources/runtime/manifest.template.json").read_bytes())
    official_hash = sha256_file(idd_path)
    if official_hash != runtime["energyplus_idd_sha256"]:
        raise ValueError("Capacity fixtures require the pinned official EnergyPlus IDD.")

    text = idd_path.read_text(encoding="utf-8-sig")
    sections = []
    for object_type in ("BranchList", "ZoneHVAC:EquipmentList", "Version"):
        start = text.index("\n" + object_type + ",") + 1
        section = text[start:text.index("\n\n", start)]
        sections.append(section)
    excerpt = ("\n\n".join(sections) + "\n").encode("utf-8")
    excerpt_path = output / "capacity-boundaries.idd.gz"
    with excerpt_path.open("wb") as compressed:
        with gzip.GzipFile(filename="", mode="wb", fileobj=compressed, mtime=0) as stream:
            stream.write(excerpt)

    cases = []
    for profile in ("default", "increased"):
        capacities = dict(DEFAULT_CAPACITIES)
        if profile == "increased":
            capacities.update({"BranchList": 1201, "ZoneHVAC:EquipmentList": 81})
        install(capacities, patch_equipment_helpers=False)
        for object_type, groups in (
            ("BranchList", 1200), ("BranchList", 1201),
            ("ZoneHVAC:EquipmentList", 80), ("ZoneHVAC:EquipmentList", 81),
        ):
            fields = ["Branches"] if object_type == "BranchList" else ["Equipment", "SequentialLoad"]
            for i in range(1, groups + 1):
                if object_type == "BranchList":
                    fields.append(f"Branch {i}")
                else:
                    fields.extend(["ZoneHVAC:Baseboard:Convective:Electric", f"Unit {i}", i, i, None, None])
            # References need a full HVAC model; the upstream boundary tested here is structural.
            idf = IDF(ensure_validity=False, create_required=False)
            idf[object_type].append(fields)
            try:
                accepted = check_idf(idf)
                error = None
            except CapacityError as exc:
                accepted = False
                error = str(exc)
            if accepted != (groups <= capacities[object_type]):
                raise ValueError(f"Unexpected capacity result for {profile} {object_type} {groups}: {error}")
            cases.append({"profile": profile, "object": object_type, "groups": groups,
                          "fields": len(fields), "accepted": accepted, "error": error})
    control = IDF(ensure_validity=False, create_required=False)
    control["Version"].append(["26.2", "extra"])
    try:
        check_idf(control)
    except CapacityError as exc:
        fixed_overflow = str(exc)
    else:
        raise ValueError("Unexpected acceptance of a surplus non-extensible Version field.")
    write_json(output / "idf-capacity-oracle.json", {
        "schema": "dragons.python-reference.idf-capacity.v1", "upstream_commit": commit,
        "source_path": source_path, "source_sha256": source_entry["content_hash"],
        "symbol": symbol["symbol"], "symbol_sha256": symbol["symbol_hash"],
        "official_idd_sha256": official_hash, "excerpt_sha256": sha256_bytes(excerpt),
        "nonextensible_version_error": fixed_overflow, "cases": cases,
    })


def generate() -> None:
    args = parse_arguments()
    repository_root = args.repository_root.resolve()
    upstream_root = args.upstream_root.resolve()
    output = args.output.resolve()
    if sys.version_info[:3] != REQUIRED_PYTHON:
        raise SystemExit(
            f"Reference generation requires Python {'.'.join(map(str, REQUIRED_PYTHON))}; "
            f"found {'.'.join(map(str, sys.version_info[:3]))}."
        )
    if os.environ.get("PYTHONHASHSEED") != "0":
        raise SystemExit("PYTHONHASHSEED=0 is required for deterministic upstream iteration.")

    lock_path = args.lock
    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    actual_commit = git_commit(upstream_root)
    if actual_commit.lower() != str(lock["commit"]).lower():
        raise SystemExit(f"Upstream commit mismatch: expected {lock['commit']}, found {actual_commit}.")
    verify_ported_data(repository_root, upstream_root, lock)
    for generator_name, fixture_name in (
        ("generate_main_imugi_oracle.py", "imugi-definitions-oracle.json"),
        ("generate_main_imugi_schema_oracle.py", "imugi-schema-oracle.json"),
        ("generate_main_imugi_append_oracle.py", "imugi-append-oracle.json"),
        ("generate_main_epsimple_sources.py", "epsimple-sources-oracle.json"),
        ("generate_main_idragon_launcher.py", "idragon-launcher-oracle.json"),
        ("generate_main_idragon_fundamentals.py", "idragon-fundamentals-oracle.json"),
        ("generate_main_imugi_objects_oracle.py", "imugi-objects-oracle.json"),
    ):
        generator = runpy.run_path(str(Path(__file__).with_name(generator_name)))
        write_json(output / fixture_name, generator["generate"](repository_root, upstream_root, actual_commit))
    write_json(output / "epsimple-constant-values.json", epsimple_constants(repository_root, upstream_root, actual_commit))
    write_json(output / "day-schedule-metrics-oracle.json",
               day_schedule_metrics(repository_root, upstream_root, actual_commit))

    # Imports deliberately occur only after the stdlib launcher inserts the
    # isolated dependency and upstream source roots.
    import epsimple
    import idragon
    from epsimple.core import (
        FenestrationConstruction,
        GreenRetrofitModel,
        Material,
        Profile,
        SurfaceBoundaryCondition,
        SurfaceConstruction,
        SurfaceType,
    )
    from epsimple.core.model import (
        ADDR_WEATHER_TABLE,
        CLIMATE_TABLE,
        address_to_weather,
    )

    write_json(output / "exterior-floor-average-oracle.json",
               exterior_floor_average(repository_root, upstream_root, lock))
    expected_epsimple = str(lock["modules"]["epsimple"]["version"])
    expected_idragon = str(lock["modules"]["idragon"]["version"])
    if epsimple.__version__ != expected_epsimple or idragon.__version__ != expected_idragon:
        raise SystemExit(
            "Upstream package version mismatch: "
            f"epsimple={epsimple.__version__}, idragon={idragon.__version__}."
        )

    dependency_versions = {
        package: importlib.metadata.version(package) for package in DEPENDENCIES
    }
    metadata = {
        "schema": f"{SCHEMA_PREFIX}.metadata.v1",
        "upstream_commit": actual_commit,
        "epsimple_version": epsimple.__version__,
        "idragon_version": idragon.__version__,
        "python_version": ".".join(map(str, sys.version_info[:3])),
        "python_hash_seed": 0,
        "dependencies": dependency_versions,
    }
    write_json(output / "metadata.json", metadata)

    database_outputs = (
        (
            "material-database.json",
            "material-database.v1",
            Material.get_DB("__all__", as_dict=True),
        ),
        (
            "surface-construction-database.json",
            "surface-construction-database.v1",
            SurfaceConstruction.get_DB("__all__", as_dict=True),
        ),
        (
            "fenestration-construction-database.json",
            "fenestration-construction-database.v1",
            FenestrationConstruction.get_DB("__all__", as_dict=True),
        ),
        (
            "profile-database.json",
            "profile-database.v1",
            Profile.get_DB("__all__", as_dict=True),
        ),
    )
    for filename, schema_suffix, items in database_outputs:
        # Preserve upstream CSV iteration order. A canonical fingerprint is
        # included so ports can also compare as an order-independent set.
        unordered = sorted((canonical_key(item) for item in items))
        write_json(
            output / filename,
            {
                "schema": f"{SCHEMA_PREFIX}.{schema_suffix}",
                "count": len(items),
                "unordered_sha256": sha256_bytes("\n".join(unordered).encode("utf-8")),
                "items": items,
            },
        )

    write_json(
        output / "database-query-oracle.json",
        generate_database_query_oracle(
            actual_commit,
            SurfaceConstruction,
            FenestrationConstruction,
            SurfaceType,
            SurfaceBoundaryCondition,
            ADDR_WEATHER_TABLE,
            CLIMATE_TABLE,
            address_to_weather,
        ),
    )

    fixture_path = upstream_root / lock["fixtures"]["ashrae_140_modified_grm"]
    fixture_hash = sha256_file(fixture_path)
    model = GreenRetrofitModel.from_grjson(str(fixture_path))
    write_json(
        output / "ashrae-140-modified.model.json",
        summarize_model(model, fixture_hash),
    )

    write_model_idf(output, "ashrae-140-modified", model.to_idf("use"))
    write_model_idf(output, "ashrae-140-modified-demand", model.to_idf("demand"))
    write_idf_capacity_cases(repository_root, upstream_root, actual_commit, args.idd, output)
    capacity = runpy.run_path(str(Path(__file__).with_name("generate_main_idragon_capacity.py")))
    write_json(output / "idragon-capacity-oracle.json", capacity["generate"](repository_root, upstream_root, actual_commit, args.idd, output))
    energy_model = runpy.run_path(str(Path(__file__).with_name("generate_main_idragon_model.py")))
    write_json(output / "idragon-model-oracle.json", energy_model["generate"](repository_root, upstream_root, actual_commit, args.idd))

    files = []
    for path in sorted(output.glob("*"), key=lambda candidate: candidate.name):
        if not path.is_file() or path.name == "manifest.json":
            continue
        files.append(
            {
                "path": path.name,
                "bytes": path.stat().st_size,
                "sha256": sha256_file(path),
            }
        )
    write_json(
        output / "manifest.json",
        {
            "schema": f"{SCHEMA_PREFIX}.manifest.v1",
            "upstream_commit": actual_commit,
            "files": files,
        },
    )
    print(f"Generated {len(files) + 1} deterministic reference files in {output}")


if __name__ == "__main__":
    generate()
