"""Prepare the next main pin in a reviewable, repository-shaped directory."""

import ast
from dataclasses import replace
from datetime import date
import hashlib
import json
from pathlib import Path
import re
import shutil
from tempfile import TemporaryDirectory

from .classifier import inspect_source_identity
from .compatibility import (
    CompatibilityConfiguration, build_public_inventory, build_reverification_matrix,
    render_compatibility_matrix, render_public_inventory,
)
from .errors import SourceError
from .evidence import ScopeDecisionRegistry, empty_symbol_evidence, render_scope_decisions, render_symbol_evidence


def _package_version(path: Path) -> str:
    tree = ast.parse(path.read_bytes(), filename=str(path))
    for node in tree.body:
        if isinstance(node, ast.ClassDef) and node.name == "PackageInfo":
            for member in node.body:
                if isinstance(member, ast.Assign) and any(
                    isinstance(name, ast.Name) and name.id == "VERSION" for name in member.targets
                ):
                    value = ast.literal_eval(member.value)
                    if isinstance(value, tuple) and len(value) == 3 and all(
                        type(part) is int and part >= 0 for part in value
                    ):
                        return ".".join(map(str, value))
    raise SourceError(f"Expected PackageInfo.VERSION as three integers in {path}")


def prepare_main(
    previous: CompatibilityConfiguration, source: Path, commit: str, checked_at: date, output: Path,
) -> None:
    """Generate a complete candidate atomically without updating the checked-in baseline."""
    if not re.fullmatch(r"[0-9a-f]{40}", commit):
        raise SourceError("An exact 40-character commit is required")
    if not inspect_source_identity(
        source, expected_repository=previous.tracker.lock.repository, expected_commit=commit,
    ).pin_verified:
        raise SourceError("Preparing a pin requires a byte-exact clone of the configured upstream")
    if output.exists():
        raise SourceError(f"Candidate directory already exists: {output}")
    previous_lock, port_map, exceptions = previous.tracker.manifest_paths
    lock = json.loads(previous_lock.read_text(encoding="utf-8"))
    lock.update(commit=commit, checked_at=checked_at.isoformat())
    for name, module in lock["modules"].items():
        module["version"] = _package_version(source / "src" / name / "constants.py")
    citation = (source / lock["source_license_declared_in"]).read_text(encoding="utf-8")
    if not re.search(r"^license:\s*" + re.escape(lock["source_license"]) + r"\s*$", citation, re.MULTILINE):
        raise SourceError("The upstream license declaration changed and requires review")

    scope = replace(previous.scope, upstream_commit=commit)
    inventory = build_public_inventory(source, scope)
    matrix = build_reverification_matrix(inventory, ())
    decisions = previous.scope_decisions
    if decisions is None:
        raise SourceError("The previous scope decisions are missing")
    symbols = inventory.symbols_by_key
    kept = tuple(
        decision for decision in decisions.decisions
        if decision.key in symbols and symbols[decision.key].symbol_hash == decision.upstream_symbol_hash
    )
    decision_keys = {d.key for d in kept}
    old_entries = previous.matrix.entries_by_key
    matrix = replace(matrix, entries=tuple(
        old_entries[entry.key] if entry.key in decision_keys else entry for entry in matrix.entries
    ))
    evidence = empty_symbol_evidence(inventory)
    if inventory.content_sha256 == previous.inventory.content_sha256:
        matrix = previous.matrix
        evidence = previous.symbol_evidence or evidence

    output.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=output.parent) as workspace:
        candidate = Path(workspace) / "candidate"
        upstream = candidate / "upstream"
        active = upstream / "main"
        active.mkdir(parents=True)

        def write(path: Path, content: str) -> None:
            path.write_text(content, encoding="utf-8", newline="\n")

        write(upstream / "main.lock.json", json.dumps(lock, ensure_ascii=False, indent=2) + "\n")
        write(active / "compatibility-scope.json", json.dumps(scope.to_data(), indent=2, sort_keys=True) + "\n")
        write(active / "public-symbol-inventory.json", render_public_inventory(inventory))
        write(active / "compatibility-matrix.json", render_compatibility_matrix(matrix))
        write(active / "symbol-evidence.json", render_symbol_evidence(evidence))
        write(active / "scope-decisions.json", render_scope_decisions(
            ScopeDecisionRegistry(commit, inventory.content_sha256, kept)
        ))
        shutil.copyfile(port_map, active / "port-map.yml")
        shutil.copyfile(exceptions, active / "compatibility-exceptions.yml")

        data = source / "src/epsimple/_data"
        files = {
            csv: candidate / "data/simple-dragon" / csv.relative_to(data)
            for csv in sorted(data.rglob("*.csv"))
        }
        if not files:
            raise SourceError("The upstream CSV data directory is missing or empty")
        fixtures = candidate / "fixtures/simple-dragon" / lock["modules"]["epsimple"]["version"]
        files.update({
            source / path: fixtures / Path(path).relative_to("examples") for path in lock["fixtures"].values()
        })
        hashes = {}
        for origin, destination in files.items():
            if not origin.is_file() or origin.is_symlink():
                raise SourceError(f"Expected an upstream data file: {origin}")
            content = origin.read_bytes()
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_bytes(content)
            hashes[origin.relative_to(source).as_posix()] = hashlib.sha256(content).hexdigest()
        manifest = {
            "schema": "dragons.upstream-data-hashes.v1",
            "algorithm": "sha256",
            "upstream_commit": commit,
            "files": hashes,
        }
        write(upstream / "data-hashes.json", json.dumps(manifest, ensure_ascii=False, indent=2) + "\n")
        candidate.rename(output)
