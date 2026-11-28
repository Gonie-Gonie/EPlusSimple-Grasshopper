# Dragons upstream tracker

This Python 3.12 development tool compares the active source pin with a
candidate source root. It classifies AST-level changes, maps affected
InvisibleDragon and SimpleDragon code and tests, and produces stable
JSON, Markdown, and sync-branch review files.

The tracker uses only the Python standard library. Generated files are allowed
only beneath the repository `temp/` directory and can be deleted at any time.

The source pin is **upstream/main.lock.json**. The current reviewed inventory
and matrix live in **upstream/main/**. After preparing the reference tree with
`dev.cmd reference -Mode Verify`, run the following commands.

```text
dev.cmd upstream validate
dev.cmd upstream compatibility-report --source-root temp/reference/upstream/main --require-verified-pin
```

The 0.8.2 pin retains the 233 reviewed scope decisions whose symbol hashes
match the 0.8.1 inventory. Each additional scope decision identifies the current
declaration and its product boundary. Each equivalence or exception claim
requires a fresh run of its current behavioral test. The release gate
reports the number of declarations still awaiting review.
Focused tracker tests read 0.7.0 receipt hashes from their corresponding
isolated native port commit.

## Updating the pin from main

The weekly **Check upstream drift** workflow fetches the branch in the lock
from `refs/heads/`, compares it with the pinned commit, and uploads the
symbol report and a repository-wide changed-file list. Changes to upstream
setup, release tooling, launcher or package metadata also trigger review.
To repeat the comparison in PowerShell, start with a current reference checkout.

```powershell
.\dev.cmd reference -Mode Verify
$pin = Get-Content upstream/main.lock.json -Raw | ConvertFrom-Json
$source = 'temp/upstream-tracker/next-source'
if (-not (Test-Path "$source/.git")) {
    git clone --config core.autocrlf=false --no-checkout $pin.repository $source
}
git -C $source fetch origin "refs/heads/$($pin.branch)"
$next = (git -C $source rev-parse FETCH_HEAD).Trim()
git -C $source checkout --detach $next
git -C $source diff --name-status $pin.commit $next
.\dev.cmd upstream compare --baseline-source temp/reference/upstream/main --current-source $source --require-verified-pin --output-dir temp/upstream-tracker/review
$candidate = "temp/upstream-tracker/candidate-$next"
.\dev.cmd upstream prepare-main --source-root $source --commit $next --output-dir $candidate
```

`prepare-main` reads each Python `PackageInfo.VERSION`, checks the declared
source license, and stages the new lock, all packaged CSVs, selected GRM/GRR
examples, byte hashes, public inventory, scope, matrix and evidence registry.
Pass `--checked-at YYYY-MM-DD` to reproduce the lock's review date. Use a new
output directory for each run. The candidate preserves only scope exclusions
whose source path, declaration and symbol hash still match. A changed pin
requires fresh implementation and test evidence. The port map and exception
file are starting points for review. Compare each changed class and function
against the matching C# code and tests in `review/report.md`, and update those
two YAML files after checking the affected behavior.

Review generated files and copy the approved candidate in PowerShell.

```powershell
git diff --no-index -- upstream/main.lock.json "$candidate/upstream/main.lock.json"
git diff --no-index -- upstream/data-hashes.json "$candidate/upstream/data-hashes.json"
Copy-Item "$candidate/upstream/*.json" upstream -Force
Copy-Item "$candidate/upstream/main/*" upstream/main -Force
Copy-Item "$candidate/data/simple-dragon/*" data/simple-dragon -Recurse -Force
Copy-Item "$candidate/fixtures/simple-dragon/*" fixtures/simple-dragon -Recurse -Force
```

Remove any previously packaged CSV absent from the candidate manifest and
review any renamed example paths. Update the current commit, versioned GRM
paths and input hashes in `fixtures/compatibility/cases.json`. Review
`scripts/setup/setup.ps1` and `scripts/setup/requirements-dev.txt` in the
candidate source. For a changed EnergyPlus build or weather archive, update
the corresponding `resources/runtime` manifests, local setup and packaging
checks against the distributor's archives. Update the finite-count tests for
changes in the upstream data and public declarations. Generate the new
reference outputs, review them, then run both verification gates.

```powershell
.\dev.cmd setup -InstallEnergyPlus -RequireEnergyPlus
.\dev.cmd reference
.\dev.cmd reference -UpdateBaseline
.\dev.cmd reference -Mode Verify
.\dev.cmd compatibility -SkipReferencePreparation
.\tests\UpstreamTracker\run-tests.cmd
.\dev.cmd upstream validate
.\dev.cmd upstream compatibility-report --source-root temp/reference/upstream/main --require-verified-pin
```

Run the tracker from the committed review checkout when inspecting release
status. The scope policy document and source evidence bind to that checkout's
Git blobs. `compatibility-gate` returns exit code 5 while declarations still
require reverification.

`validate` succeeds when every public inventory symbol has exactly one allowed
classification. Its JSON output reports `compatibility.complete: false` while
any symbol remains `needs_reverification`; it never upgrades a coarse
`implemented` or `enhanced` port-map row—or a prepared evidence-registry
entry—to symbol-level equivalence.

Regenerate the pinned AST-declared public inventory into disposable `temp/`
output, then compare it byte-for-byte with the tracked manifest:

```text
.\dev.cmd upstream inventory ^
  --source-root temp/reference/upstream/main ^
  --output temp/upstream-tracker/public-symbol-inventory.json
```

The inventory command requires a byte-exact Git clone at the locked commit and
origin. Pin verification ignores index shortcuts and compares every working
file directly with its `HEAD` blob; hidden `assume-unchanged`/`skip-worktree`
changes, replacement objects, missing files, and all untracked files are
rejected. Managed reference clones disable `core.autocrlf` before checkout so
this byte-level result is reproducible on Windows. Inventory schema v2 preserves
`symbol_hash`, `signature_hash`, and
`body_hash` for every exact path/symbol pair as well as the pinned commit. The
policy includes public top-level declarations, public members of public
classes, class dunder methods such as `__init__`, and uppercase assignment
targets as constants (including computed constants); private names,
imports/re-exports, lowercase runtime assignments, and function-local
declarations are excluded explicitly in `upstream/main/compatibility-scope.json`.

If a previously tracked inventory came from a line-ending-converted checkout,
rebind its dependent registries only after proving the complete AST and symbol
contract is unchanged:

```text
.\dev.cmd upstream rebase-inventory ^
  --replacement-inventory temp/upstream-tracker/public-symbol-inventory.json ^
  --output-dir temp/upstream-tracker/rebased
```

The command fails if any path, AST hash, symbol, signature, body, or symbol hash
changed; it writes generated candidates beneath `temp/` and never overwrites
the reviewed manifests directly.

`upstream/main/symbol-evidence.json` binds an implementation symbol and one or more
exact assertion ids to that upstream symbol hash. A receipt definition must
name one test file and one test symbol—globs and directory-level claims are
rejected. Implementation and test files must be regular files committed in the
repository `HEAD`, their declared Python or C# symbols must be present, and
their source SHA-256 bindings must still match. PowerShell source bindings stay
disabled until an AST-backed inspector is available. Definitions declaring skipped, failed, or
structural-only evidence are invalid, and an active-load claim must declare a
nonzero exercised load. The registry can contain prepared evidence for a
`needs_reverification` symbol, but that does not change its matrix
classification.

`upstream/main/scope-decisions.json` records every `out_of_scope` decision separately
by path, symbol, and upstream symbol hash. The matrix must reference the exact
decision id. Missing, extra, duplicate, stale, or broad scope decisions fail
configuration validation.

The 252-symbol `apply-safe-scope` generator belongs to the historical 0.7.0
inventory. Its fixed input digest rejects use with a later inventory.
New or changed symbols require individual review.

Create a review template for a newly generated inventory without inferring
equivalence:

```text
.\dev.cmd upstream ^
  --public-symbol-inventory temp/upstream-tracker/public-symbol-inventory.json ^
  matrix-template ^
  --output temp/upstream-tracker/compatibility-matrix-template.json
```

Every symbol starts as `needs_reverification`. An approved exception is bound
to the exact upstream symbol hash, but its declaration alone is still only a
candidate: both `equivalent` and `exception` rows require exact executed
assertion receipts before the matrix can complete them.

Write the machine-readable compatibility report using the exact pinned clone:

```text
.\dev.cmd upstream compatibility-report ^
  --source-root temp/reference/upstream/main ^
  --require-verified-pin
```

For every matrix entry classified `equivalent` or `exception`, the report also
requires an executed assertion result. External test collectors may emit
`dragons.upstream-evidence-results.v1` JSON containing the exact
`assertion_id`, pass/skip/structural flags, exercised-load category, and a
deterministic `output_sha256`. Each result is also bound to the exact test path,
test symbol, and test-source SHA-256; the artifact itself records the exact
collector path, symbol, and source SHA-256. It also carries the complete
`symbol-evidence.json` content hash, so a result collected before any
implementation, test, receipt, or expected-output binding changed is rejected.
Supply one or more collector artifacts to the diagnostic report with:

```text
.\dev.cmd upstream compatibility-report ^
  --source-root temp/reference/upstream/main ^
  --evidence-results temp/test-results/core-symbol-receipts.json ^
  --evidence-results temp/test-results/energyplus-symbol-receipts.json
```

The report rejects missing or duplicate assertions, failed/skipped/structural-only
results, stale inventory or evidence-registry bindings, output-hash mismatches,
and zero-load results used to claim active-load behavior. A static registry
declaration alone never satisfies `gate.required_symbol_evidence_satisfied`
when any `equivalent` or `exception` row requires assertions.

Externally supplied JSON is deliberately non-authoritative: it can diagnose
exact binding problems, but it cannot make the release compatibility gate pass.
`--collect-evidence` is mutually exclusive with `--evidence-results`. It creates
`temp/u/<uuid>`, launches the exact tracked collector as
an isolated standard-library Python child, performs an isolated locked restore
of each requested test project without globally overriding its declared target
framework set, then runs a fresh `dotnet test --no-restore` build for the
requested target (never `--no-build`). The parent independently reparses the
TRX and case records and seals the result only in memory:

```text
.\dev.cmd upstream compatibility-report ^
  --source-root temp/reference/upstream/main ^
  --require-verified-pin ^
  --collect-evidence
```

For the active pin, each test project runs with the exact 0.7 receipt
methods excluded, as in the regular build. The collector derives those
method names from the byte-pinned historical registry in the isolated
checkout. Parent and child reconstruct the command independently. Binding
an active assertion to one of those historical test methods fails collection.

The session requires a byte-exact clean repository and binds the repository
HEAD, canonical inventory and evidence registries, required assertion ids,
tracked source/project/Directory/NuGet inputs, the MSBuild-evaluated
requested-target `ProjectReference`, `Compile`, `PackageReference`, and
`AssemblyName` graph, every tracked `packages.lock.json`, pinned `global.json`, exact
SDK root and complete SDK-root file/hash manifest, dotnet executable SHA-256,
target framework, absolute Git executable path/SHA-256,
the separate restore/test commands and exits, both stdout/stderr pairs, TRX,
fresh test DLL, and all relevant implementation DLLs. Output, object, results,
record, and NuGet
directories are unique to the session. A foreign TRX `codeBase`, ambiguous
class/method or theory case, skipped/structural-only assertion, wrong exercised
load, stale file, symlink/junction/hardlink, or repository mutation fails closed.

The worker derives the exact required assertion-id closure directly from the
tracked public-symbol inventory, compatibility matrix classifications, and
symbol-evidence receipts. The caller-provided id list must be byte-for-byte the
same sorted closure; it cannot select a convenient subset.

No build runs from the developer working tree. Before launching dotnet, the
parent copies every regular file in the verified `HEAD` tree byte-for-byte into
`temp/u/<uuid>/s`, with no `.git` directory or extra files, and binds the
ordered per-file hashes plus their aggregate tree hash into the signed request.
Both parent and child verify that isolated tree before and after the fresh build.
Consequently, a source file hidden by `.gitignore`, `.git/info/exclude`, or a
default SDK compile glob cannot enter the trusted build.

The dotnet process receives only a small allowlist of operating-system process
variables plus collector-owned CLI-home, roaming/local application-data, user
profile, temporary, record, package, and verified-dotnet search paths;
arbitrary environment variables are never promoted to MSBuild properties.
Nearest tracked `Directory.Build.props`, `Directory.Build.targets`, and
`Directory.Packages.props` paths are fixed explicitly within the isolated tree,
the exact tracked root `NuGet.config` is the restore config, and custom before/
after common targets are fixed to verified-nonexistent isolated paths. User
environment values therefore cannot redirect imports, SDKs, package roots, or
restore sources.

Each evaluated graph is produced only after an isolated locked restore. The
child independently restores and evaluates it again before `dotnet test`, and
the parent performs a third restore/evaluation while validating the signed
child result. Conditional/import-added project references and SDK default
compile items therefore cannot be replaced by static XML guesses. All tracked
`.csproj`, `.props`, and `.targets` files reject DTD/entity declarations before
MSBuild runs. Automatic MSBuild response files are disabled with
`/noAutoResponse` on restore, evaluation, and test commands.

The parent sends the request and a one-session secret to the tracked child over
stdin. Request/result HMACs prevent stale files, crossed sessions, and
post-execution disk substitution from being accepted; they are not a sandbox
against arbitrary Python code already executing inside the parent process. The
actual authority is the parent's direct child launch plus exact artifact
revalidation and a one-use, object-identity-bound in-memory capability. The
capability and seal are never serialized.

The session persists canonical `q.json` (request), `z.json` (validated child
result), `i.json` (artifact index), and `a.json` (authority receipt). The
compatibility report exposes the session id, receipt/index paths, and hashes
only for a still-live authoritative result. It also seals the independently
recomputed project, assertion, and indexed-artifact counts; `artifact_count`
means exactly the number of entries in `i.json.artifacts` and excludes `i.json`
and `a.json` themselves. Release validation rereads every source artifact once
through a locked handle, rejects unsafe paths, reparse points, and hardlinks,
and reconciles the request, child result, index, receipt, compatibility report,
repository HEAD, manifest, toolchain, and framework bindings. The exact held
bytes for `q.json`, `z.json`, every generated/evaluation props file, stdout,
stderr, TRX, test and implementation DLLs, and every evidence record are copied
under `artifacts/release/trusted-evidence/<session>/artifacts`; the receipt and
index are copied beside that directory. The release checksum inventory covers
the complete self-contained bundle. Receipt/index request and child hashes must
equal the actual held `q.json` and `z.json` bytes, not merely each other. The
release also strict-reads the tracked and isolated `upstream/main/symbol-evidence.json`,
recomputes its canonical content hash, and requires an exact assertion-id and
field bijection across its receipts, the request plan, aggregate child results,
and per-project child results. Every assertion must be passed, non-skipped,
non-structural, and match the receipt's output/load/test binding; every project
must exit zero and reproduce the request command and evaluated graph. The
authority receipt's EvidenceResults hash is independently recomputed. Parent
validation adds its `g2` build-props descriptor to each validated `z.json`
project, so the artifact index can never serve as its own descriptor oracle.

Each xUnit case must emit one `dragons.trusted-evidence-record.v1` JSON file
to the directory in `DRAGONS_EVIDENCE_RECORDS_DIRECTORY`, using the nonce in
`DRAGONS_EVIDENCE_SESSION_NONCE`. Required fields are `assertion_id`, exact
TRX `test_case`, `exercised_load`, `structural_only: false`, and a finite JSON
`output`. Theory cases are ordered by exact TRX name and the collector computes
`sha256(canonical-json({"cases":[{"output":...,"test_case":...}, ...]}))`.
Read tracked test inputs relative to `TrustedEvidenceRecorder.SourceRoot`. During
collection it resolves to the verified `s` snapshot. Use `Path.GetTempPath()`
for writable test data. The collector gives each project its own temporary
directory. A test that runs EnergyPlus obtains the installed runtime from host
setup and verifies the runtime and weather hashes against the pinned fixtures.
Tests can link the tracked
`tools/upstream-tracker/csharp/TrustedEvidenceRecorder.cs` helper with one exact
literal `<Compile Include="..." Link="TrustedEvidenceRecorder.cs" />`; the
collector includes such linked sources in its input closure. The helper never
allows a structural-only declaration. With neither collector environment
variable present it is a no-op for ordinary local test runs; exactly one
variable is an error, and with both present it emits the strict record above.

Run the fail-closed completion gate:

```text
.\dev.cmd upstream compatibility-gate ^
  --source-root temp/reference/upstream/main ^
  --collect-evidence
```

For a valid verified clone, the gate returns exit code `5` until its generated
inventory matches the tracked inventory, every symbol is classified, and no
`needs_reverification` entries remain. Invalid configuration or source identity
returns exit code `2`. Reports and generated templates stay beneath
`temp/upstream-tracker/`.

Generate Python 3.12 AST hashes for a pinned or candidate source tree:

```text
.\dev.cmd upstream hash --source-root <source-root>
```

Compare two trees and write a review package under `temp/upstream-tracker`:

```text
.\dev.cmd upstream compare ^
  --baseline-source <pinned-source-root> ^
  --current-source <candidate-source-root> ^
  --require-verified-pin
```

Use `--fail-on-drift` for a strict scheduled check or
`--fail-on-unmapped` to reject changes that do not resolve through the current
port map. A source export without Git metadata is accepted for local analysis,
but its report records `pin_verified: false`.
