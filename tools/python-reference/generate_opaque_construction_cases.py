"""Probe IDragon material validation, fixed thickness boundaries, construction metrics and equality."""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import struct
import subprocess
import sys

PROPERTIES = ("conductivity", "density", "specific_heat", "thermal_absorptance", "solar_absorptance", "visible_absorptance")


def bits(x):
    return struct.pack(">d", x).hex()


def outcome(call):
    try:
        call()
    except (TypeError, ValueError, AttributeError) as error:
        return type(error).__name__
    return "accepted"


def generate(repository, upstream, output):
    from idragon.dragon import construction as c

    source_path = "src/idragon/dragon/construction.py"
    source = (upstream / source_path).resolve()
    digest = "sha256:" + hashlib.sha256(source.read_bytes()).hexdigest()
    inventory = json.loads((repository / "upstream/main/public-symbol-inventory.json").read_bytes())
    commit = subprocess.check_output(["git", "-C", str(upstream), "rev-parse", "HEAD"], text=True).strip()
    lock = json.loads((repository / "upstream/main.lock.json").read_bytes())
    if (commit != lock["commit"] or commit != inventory["upstream_commit"] or source != Path(c.__file__).resolve()
            or digest != next(r["content_hash"] for r in inventory["files"] if r["path"] == source_path)):
        raise ValueError("Construction source does not match the current upstream inventory.")

    items = []
    def row(identifier, targets, inputs, results):
        items.append({"id": identifier, "targets": targets, "inputs": inputs, "python": results})

    def material(values, name="M"):
        return c.Material(name, *values[:3], **dict(zip(PROPERTIES[3:], values[3:])))

    material_class = ["Material", "Material.__init__"]
    layer_class = ["Layer", "Layer.__init__"]
    assembly_class = ["Construction", "Construction.__init__"]
    for key, vals in (("standard", [0.42, 810, 900, 0.8, 0.45, 0.63]),
                      ("bounds", [0.06, 500, 100, 0, 1, 0])):
        mat = material(vals)
        row("material-state-" + key, material_class + ["Material." + p for p in PROPERTIES], {"values": vals},
            {"values": [bits(getattr(mat, p)) for p in PROPERTIES]})
    base = [0.42, 810, 900, 0.8, 0.45, 0.63]
    for j, prop in enumerate(PROPERTIES):
        values = ([0, -1, math.nextafter(0, math.inf), 1] if j < 2 else
                  [99, 100, 101] if j == 2 else [-0.01, 0, 0.5, 1, 1.01]) + [math.nan, math.inf, -math.inf]
        for v in values:
            vals = base.copy()
            vals[j] = v
            mat = material(base)
            row("material-" + prop + "-" + bits(v), material_class + ["Material." + prop],
                {"property": j, "bits": bits(v)},
                {"created": outcome(lambda: material(vals)), "assigned": outcome(lambda: setattr(mat, prop, v))})
    mat, other = material(base), material([0.05, 680, 1200, 0.5, 0.4, 0.3], "N")
    for thickness in (0, -1, 0.001, math.nextafter(0.003, 0), 0.003, math.nextafter(0.003, math.inf), 0.005,
                      0.15, math.nan, math.inf, -math.inf):
        layer = c.Layer("L", mat, 0.015)
        row("layer-thickness-" + bits(thickness), layer_class + ["Layer.thickness"],
            {"bits": bits(thickness)}, {"created": outcome(lambda: c.Layer("L", mat, thickness)),
                                        "assigned": outcome(lambda: setattr(layer, "thickness", thickness))})
    for key, thickness in (("four-mm", 0.004), ("five-cm", 0.05)):
        layer = c.Layer("L", mat, thickness)
        before = [bits(layer.thickness), bits(layer.U), bits(layer.heat_capacity)]
        retained = layer.material is mat
        layer.material = other
        row("layer-state-" + key, layer_class + ["Layer.material", "Layer.thickness", "Layer.U", "Layer.heat_capacity"],
            {"thickness": thickness}, {"before": before,
             "after": [bits(layer.thickness), bits(layer.U), bits(layer.heat_capacity)], "retained": retained,
             "reassigned": layer.material is other})
    for key, thickness in (("two", [0.004, 0.010]), ("three", [0.008, 0.019, 0.035])):
        layers = [c.Layer("Layer" + str(i), mat if i % 2 == 0 else other, t) for i, t in enumerate(thickness)]
        obj = c.Construction("Wall", *layers)
        rev = obj.reversed()
        explicit = obj.reversed("Named")
        paired = c.Construction("Wall", *[x for l in layers for x in (l.material, l.thickness)])
        row("assembly-state-" + key, assembly_class + ["Construction.U", "Construction.heat_capacity",
            "Construction.thickness", "Construction.reversed"], {"thicknesses": thickness},
            {"aggregate": [bits(obj.U), bits(obj.heat_capacity), bits(obj.thickness)],
             "layer_names": [l.name for l in obj.layers], "paired_names": [l.name for l in paired.layers],
             "reversed_names": [l.name for l in rev.layers], "reversed_name": rev.name, "explicit_name": explicit.name,
             "original_alias": all(l is v for l, v in zip(layers, obj.layers)),
             "reversed_alias": all(l is v for l, v in zip(reversed(layers), rev.layers))})
    empty = c.Construction("Empty")
    row("empty-construction", assembly_class, {}, {"accepted": len(empty.layers) == 0})
    mat2 = material(base)
    l1, l2 = c.Layer("First", mat, .01), c.Layer("Second", mat2, .01)
    original, copy = c.Construction("A", l1), c.Construction("A", l2)
    for label, a, b, different in (
            ("Material", mat, mat2, other), ("Layer", l1, l2, c.Layer("First", other, .01)),
            ("Construction", original, copy, c.Construction("Other", l1))):
        row("equality-" + label, [label + ".__eq__"], {},
            {"same": a == a, "equal": a == b, "different": a == different, "null": outcome(lambda: a == None)})
    for label, a, b in (("Layer", l1, l2), ("Construction", original, copy)):
        row("hash-" + label, [label + ".__hash__"], {},
            {"a_name": hash(a) == hash(a.name), "b_name": hash(b) == hash(b.name),
             "same_hash": hash(a) == hash(b), "equal": a == b})
    names = {name for item in items for name in item["targets"]}
    symbols = {s["symbol"]: s["symbol_hash"] for s in inventory["symbols"] if s["path"] == source_path and s["symbol"] in names}
    if len(symbols) != 25 or set(symbols) != names:
        raise ValueError(f"Unexpected opaque construction domain: {len(symbols)}")
    result = {"schema": "dragons.python-reference.current-opaque-construction.v1", "source": source_path,
              "source_sha256": digest, "upstream_commit": commit, "symbols": symbols, "cases": items}
    output.write_text(json.dumps(result, ensure_ascii=False, sort_keys=True, allow_nan=False, indent=2)
                      + "\n", encoding="utf8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", type=Path, required=True)
    parser.add_argument("--upstream-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if sys.version_info[:3] != (3, 12, 7) or os.environ.get("PYTHONHASHSEED") != "0":
        raise ValueError("Use CPython 3.12.7 with PYTHONHASHSEED=0.")
    generate(options.repository_root, options.upstream_root, options.output)
