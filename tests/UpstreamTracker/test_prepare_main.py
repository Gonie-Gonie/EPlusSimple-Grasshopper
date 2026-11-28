from dataclasses import replace
from datetime import date
import json
import subprocess
import unittest

from support import TemporaryWorkspace, write_configuration
from dragons_upstream_tracker.compatibility import (
    CompatibilityConfiguration, CompatibilityScope, build_public_inventory, build_reverification_matrix,
)
from dragons_upstream_tracker.config import load_configuration
from dragons_upstream_tracker.evidence import ScopeDecision, ScopeDecisionRegistry, empty_symbol_evidence
from dragons_upstream_tracker.refresh import prepare_main


class PrepareMainTests(unittest.TestCase):
    def test_changed_pin_carries_only_exact_scope_decisions_and_copies_new_data(self):
        with TemporaryWorkspace() as workspace:
            source = workspace.path / "src-checkout"
            api = workspace.write("src-checkout/src/epsimple/api.py", "FIRST = 1\nSECOND = 2\n")
            version = workspace.write("src-checkout/src/epsimple/constants.py", "class PackageInfo:\n    VERSION = (0, 8, 1)\n")
            csv = workspace.write("src-checkout/src/epsimple/_data/new.csv", "name\nupdated\n")
            workspace.write("src-checkout/examples/grm/a.grm", "{}\n")
            workspace.write("src-checkout/citation.cff", "license: MIT\n")

            def git(*args: str) -> str:
                return subprocess.check_output(["git", "-C", source, *args], text=True).strip()

            git("init", "--quiet")
            git("config", "core.autocrlf", "false")
            git("config", "user.name", "Test")
            git("config", "user.email", "test@example.invalid")
            git("remote", "add", "origin", "https://example.invalid/historical-source.git")
            git("add", ".")
            git("commit", "--quiet", "-m", "Base")
            base = git("rev-parse", "HEAD")
            lock, mapping, exceptions = write_configuration(workspace, mapping_path="src/epsimple/api.py")
            data = json.loads(lock.read_text("utf-8"))
            data.update(
                commit=base, source_license="MIT", source_license_declared_in="citation.cff",
                modules={"epsimple": {"version": "0.8.1", "paths": ["src/epsimple"]}},
                fixtures={"sample": "examples/grm/a.grm"},
            )
            lock = workspace.write("config/main.lock.json", json.dumps(data))
            tracker = load_configuration(lock, mapping, exceptions)
            scope = CompatibilityScope(base, ("src/epsimple",))
            inventory = build_public_inventory(source, scope)
            matrix = build_reverification_matrix(inventory, ())
            decisions = tuple(
                ScopeDecision(
                    "item-" + symbol.symbol.lower(), symbol.path, symbol.symbol, symbol.symbol_hash,
                    "out_of_scope", "product", "reason", "scope.md#scope", "approved",
                )
                for symbol in inventory.symbols if symbol.path.endswith("/api.py")
            )
            by_key = {decision.key: decision for decision in decisions}
            entries = []
            for entry in matrix.entries:
                if entry.key in by_key:
                    entry = replace(
                        entry, classification="out_of_scope", rationale="reason",
                        evidence=(f"upstream/main/scope-decisions.json#{by_key[entry.key].identifier}",),
                    )
                entries.append(entry)
            previous = CompatibilityConfiguration(
                tracker, scope, inventory, replace(matrix, entries=tuple(entries)),
                empty_symbol_evidence(inventory), ScopeDecisionRegistry(base, inventory.content_sha256, decisions),
            )
            api.write_text("FIRST = 1\nSECOND = 3\nTHIRD = 4\n", encoding="utf-8", newline="\n")
            version.write_text("class PackageInfo:\n    VERSION = (0, 9, 0)\n", encoding="utf-8", newline="\n")
            git("commit", "--quiet", "-am", "Next")
            new_commit = git("rev-parse", "HEAD")
            output = workspace.path / "candidate"
            prepare_main(previous, source, new_commit, date(2026, 11, 28), output)
            main = output / "upstream/main"
            new_lock = json.loads((output / "upstream/main.lock.json").read_bytes())
            self.assertEqual(new_commit, new_lock["commit"])
            self.assertEqual("0.9.0", new_lock["modules"]["epsimple"]["version"])
            self.assertEqual(csv.read_bytes(), (output / "data/simple-dragon/new.csv").read_bytes())
            self.assertEqual(b"{}\n", (output / "fixtures/simple-dragon/0.9.0/grm/a.grm").read_bytes())
            new_decisions = json.loads((main / "scope-decisions.json").read_bytes())["decisions"]
            evidence = json.loads((main / "symbol-evidence.json").read_bytes())["entries"]
            statuses = json.loads((main / "compatibility-matrix.json").read_bytes())["classifications"]
            self.assertEqual(["FIRST"], [decision["symbol"] for decision in new_decisions])
            self.assertEqual([], evidence)
            self.assertEqual(1, statuses.count("out_of_scope"))
