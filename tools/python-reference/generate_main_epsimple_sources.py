"""Observe source-system construction, GRM identity, conversion and fuel mappings in the pinned module."""

import hashlib
import json
from pathlib import Path
import re
import tempfile
from types import SimpleNamespace


def generate(repository: Path, upstream: Path, commit: str) -> dict:
    from epsimple.core import hvac
    from epsimple.core import GreenRetrofitModel

    path = "src/epsimple/core/hvac.py"
    inv = json.loads((repository/"upstream/main/public-symbol-inventory.json").read_bytes())
    source = Path(hvac.__file__).resolve()
    if (inv["upstream_commit"] != commit or source != (upstream/path).resolve()
        or next(f["content_hash"] for f in inv["files"] if f["path"] == path)
        != "sha256:"+hashlib.sha256(source.read_bytes()).hexdigest()):
        raise ValueError("High-level HVAC sources must match the active upstream.")
    wanted = {
        "AbsorptionChiller": ("", "__init__", "to_dragon"), "Boiler": ("", "__init__", "__eq__", "__str__", "to_dragon"),
        "Chiller": ("", "__init__", "__str__", "to_dragon"), "CompressorType": ("__str__", "to_dragon"),
        "CoolingTowerControl": ("__str__",), "CoolingTowerType": ("__str__",),
        "DistrictCooling": ("", "__eq__", "__hash__", "__init__", "__repr__", "__str__", "to_dragon"),
        "DistrictHeating": ("", "__eq__", "__init__", "__str__", "to_dragon"), "Fuel": ("", "__str__", "to_dragon"),
        "HeatPump": ("", "__init__", "to_dragon"), "NoneSource": ("", "ID", "__new__", "to_dragon"),
        "SourceSystem": ("", "TYPE_MAPPER"), "SteamBoiler": ("", "__eq__", "__hash__", "__init__", "__repr__", "__str__", "to_dragon"),
    }
    names = {name + ("."+k if k else "") for name, members in wanted.items() for k in members}
    symbols = {s["symbol"]:s["symbol_hash"] for s in inv["symbols"] if s["path"] == path and s["symbol"] in names}
    if set(symbols) != names:
        raise ValueError("One or more selected source declarations are missing.")
    mapping = {token:c.__name__ for token,c in hvac.SourceSystem.TYPE_MAPPER.items()}
    inputs = [("district_cooling",{}), ("district_heating",{}), ("heatpump",{"fuel_type":"electricity"}),
              ("heatpump",{"fuel_type":"lpg","cop_heating":3.7,"cop_cooling":3.4,"capacity_heating":17800,"capacity_cooling":13500}),
              ("steam_boiler",{"fuel_type":"natural_gas"}), ("steam_boiler",{"fuel_type":"oil","efficiency":0.83,"capacity_heating":12345}),
              ("absorption_chiller",{"fuel_type":"natural_gas"}), ("absorption_chiller",{"fuel_type":"lpg","cop_cooling":1.2,"capacity_cooling":17500,"boiler_efficiency":0.91})]
    inputs.extend(("boiler",{"fuel_type":fuel,"efficiency":0.91,"capacity_heating":15400})
                  for fuel in ("electricity","natural_gas","lpg","oil","biomass"))
    inputs.extend(("chiller",dict(compressor_type=compressor,coolingtower_type=tower,coolingtower_control=control,
                                  cop_cooling=3.7,capacity_cooling=18000,coolingtower_capacity=22000))
                  for compressor,tower,control in (("turbo","open","single-speed"),("screw","open","two-speed"),
                                                   ("reciprocating","closed","single-speed"),("screw","closed","two-speed")))
    def attributes(obj):
        keys = ("name","fuel","cop","heating_cop","cooling_cop","efficiency","capacity","heating_capacity","cooling_capacity",
                "pump_efficiency","setpoint_temperature","maximum_operating_pressure","degree_of_subcooling","compressor")
        result = {k:getattr(getattr(obj,k),"value", getattr(obj,k)) for k in keys if hasattr(obj,k)}
        for k in ("coolingtower","heatsource"):
            if hasattr(obj,k):
                result[k] = attributes(getattr(obj,k))
        result["type"] = type(obj).__name__
        return result
    cases = []
    for key, args in inputs:
        typ = hvac.SourceSystem.TYPE_MAPPER[key]
        record = dict(id="SRCE-0x100000", name="Test "+typ.__name__, **args)
        spec = SimpleNamespace(**record)
        instance = typ.from_json(spec)
        other = typ.from_json(SimpleNamespace(**{**record,"id":"SRCE-0x100003","name":"Other name"}))
        automatic = typ.from_json(SimpleNamespace(**{**record,"id":None}))
        another = typ.from_json(SimpleNamespace(**{**record,"id":None}))
        native = instance.to_dragon()
        item = {"token":key, "record":record,"class":type(instance).__name__,"name":instance.name,"id":instance.ID,
            "dragon":attributes(native),"fresh":native is not instance.to_dragon(),
            "same_properties_other_id_equal":instance == other,"hash_follows_id":hash(instance)==hash(instance.ID),
            "automatic_ids_differ":automatic.ID != another.ID,"automatic_dragon_name_is_id":automatic.to_dragon().name == automatic.ID,
            "address_repr":bool(re.search(r" at 0x[0-9a-fA-F]+>",repr(instance))),"display":str(instance)}
        if key in ("district_cooling","steam_boiler"):
            grm = repository / "fixtures/compatibility/0.8.1/two-zone-one-sided-adjacency-shared-hp.grm"
            template = json.loads(grm.read_bytes())
            resources = template["resources"]
            terminal = "radiator" if key == "steam_boiler" else "fan_coil_unit"
            supplies = resources["supply_systems"]["dx_indoor_unit"]
            resources["supply_systems"] = {terminal:supplies}
            resources["source_systems"] = {key:[record]}
            with tempfile.TemporaryDirectory(prefix="source-identities-") as folder:
                file = Path(folder) / "model.grm"
                def links():
                    file.write_text(json.dumps(template,ensure_ascii=False),encoding="utf8")
                    model = GreenRetrofitModel.from_grjson(str(file)).to_dragon()
                    sources = [zone.supply.systems[0].source for zone in model.zone]
                    return {"names":[source.name for source in sources],"shared":sources[0] is sources[1]}
                item["shared_source_links"] = links()
                resources["source_systems"][key].append({**record,"id":other.ID})
                supplies[1]["source_system_id"] = other.ID
                item["distinct_source_links"] = links()
        cases.append(item)
    enums = {}
    for cls in (hvac.Fuel,hvac.CompressorType,hvac.CoolingTowerType,hvac.CoolingTowerControl):
        values = []
        for member in cls:
            item = {"name":member.name,"value":member.value,"str":str(member),"by_name":cls[member.name] is member,"by_value":cls(member.value) is member}
            if hasattr(member,"to_dragon"):
                try:
                    item["dragon"] = member.to_dragon().value
                except NotImplementedError as exc:
                    item["error"] = type(exc).__name__
            values.append(item)
        enums[cls.__name__] = values
    none = hvac.NoneSource()
    return {"schema":"dragons.python-reference.epsimple-sources.v1","upstream_commit":commit,"symbols":{path:symbols},"cases":cases,
            "source_map":mapping, "enums":enums,"none":{"id":none.ID,"singleton":none is hvac.NoneSource(),"converted":none.to_dragon()}}
