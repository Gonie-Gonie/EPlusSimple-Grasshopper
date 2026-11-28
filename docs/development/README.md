# Dragon development documentation

This tree is for contributors, maintainers, verification work, and publication
operations. Nothing here should be presented as a normal plugin-user step.
Plugin users should start with the [user documentation](../user/README.md).

## Reproducible local workflow

Run every supported workflow through the single root wrapper:

```text
.\dev.cmd setup -InstallEnergyPlus -RequireEnergyPlus
.\dev.cmd build
```

`setup` selects or installs the pinned .NET SDK and CPython under `.tools`,
creates the isolated documentation/reference venv, verifies its hash-locked
dependencies, prepares pinned distribution archives, and detects Rhino 7 and
Rhino 8 independently. It is safe to rerun after installing another Rhino
generation.

For a fresh Windows x64 checkout, install Git and run the commands above from
the repository root. Setup restores NuGet packages and writes the selected tool
paths to `.tools/state/local.settings.json`. It checks the EnergyPlus executable,
IDD, epJSON schema and ExpandObjects against the reviewed Windows build. A
previously installed 24.2 runtime can coexist with the 26.2 development runtime.
Use `-EnergyPlusRoot <directory>` for an existing extracted 26.2 installation.
For a compile-only checkout, `dev.cmd setup -SkipEmbeddedPayloads` skips the
two large distribution archives. Run setup again with `-InstallEnergyPlus`
before the simulation and packaging gates.

To follow EPlusSimple main, compare the commit in `upstream/main.lock.json`
with `git ls-remote https://github.com/snu-bslab/EPlusSimple.git refs/heads/main`.
Review the Python module, class and function changes against the C# core before
editing the Rhino or Grasshopper adapters. Run the reference command on the
pinned checkout and the paired compatibility command on the same GRM, weather
bytes and EnergyPlus build. A successful compile or regenerated symbol inventory
alone does not establish numerical parity.

Use `dev.cmd upstream prepare-main` to stage the next pin, data copies and
symbol inventory for review. The tracker guide gives the fetch, comparison and
promotion commands. [Updating the pin from main](../../tools/upstream-tracker/README.md#updating-the-pin-from-main)

Start changes in the corresponding core class. The upstream paths below are
relative to its `src` directory. The complete Python symbol inventory lives in
`upstream/main`. Keep the Python algorithm, field order, units and defaults
together in the matching C# method so future main changes can be reviewed there.

| EPlusSimple or IDragon function | Native implementation |
|---|---|
| `epsimple/core/model.py · GreenRetrofitModel.from_grjson` | `GrmReader.Parser.ParseModel` resolves building and resource IDs |
| `epsimple/core/shape.py · Zone.get_area` | `Zone.GetArea` resolves floor and adjoining ceiling areas |
| `epsimple/core/model.py · GreenRetrofitModel._dragonize_surface` | `GreenRetrofitConverter.Converter.AddSurfaces` and `ResolveConstruction` |
| `epsimple/core/model.py · GreenRetrofitModel.to_idf` | `GreenRetrofitConversionResult.ToIdfDocument` forwards the use/demand mode |
| `idragon/dragon/model.py · EnergyModel.add_demand_system` | `EnergyModelIdfAssembler.AppendDemandSystems` |
| `idragon/dragon/hvac.py · WindTurbine.to_idf_object` | `WindTurbine.ToIdfObjects` |
| `epsimple/core/model.py · GreenRetrofitResult.to_demands` | `GreenRetrofitResultBuilder.Build` and `GreenRetrofitDemand.FromBuildingTotals` |

| Command | Maintainer purpose |
|---|---|
| `dev.cmd setup` | Prepare the reproducible SDK, Python/OODocs, Rhino, EnergyPlus, and embedded-archive environment |
| `dev.cmd build` | Restore, compile all host targets, test, and stage plugin outputs |
| `dev.cmd reference` | Generate or verify the pinned main reference (use `-Historical` for the 0.7 oracle) |
| `dev.cmd compatibility` | Compare the Python/C# engineering cases and EnergyPlus outputs |
| `dev.cmd examples` | Generate and round-trip the tracked `.gh` and `.3dm` examples |
| `dev.cmd docs` | Reflect every public component contract and build both OODocs PDFs |
| `dev.cmd package` | Produce verified Yak and portable ZIP candidates without publishing |
| `dev.cmd install` | Replace only local Dragon packages in detected Rhino installations |
| `dev.cmd release` | Build a clean, pushed, fully attested local release candidate |
| `dev.cmd clean` | Remove disposable work while preserving reusable `.tools` state |

### Test installation on a development PC

After a successful build, close Rhino and run the following commands to
replace both Dragon products in the detected Rhino 7 and 8 package folders.

```powershell
.\dev.cmd package -SkipBuild -NoRestore
.\dev.cmd install -UseExistingPackages
.\dev.cmd smoke -Source InstalledPackage -Target All -Scenario Both
```

The installer verifies each Yak against the package index and lists the
installed products and version. For this candidate both entries should show
`0.2.0`. Open Grasshopper in each target host to check the two Dragon tabs.

### Replaying the 0.7.0 compatibility receipts

The normal build runs the current C# regression and integration tests. The 57
test methods named in `upstream/symbol-evidence.json` also verify the literal
source bytes of the 0.7.0 port. Reproduce those receipts from a detached checkout
of the matching port commit, using its own SDK, EnergyPlus 24.2 and upstream
commit `847b01f68f438f560a986072bcaa7768fbf67897`. Run from PowerShell in a
clone with repository history. Pick an unused short directory for the checkout.

```powershell
git worktree add --detach ..\dragon07 9942b3c38e6b16a9c9b95641979d38c1d72829d4
Push-Location ..\dragon07
.\dev.cmd setup -InstallEnergyPlus -RequireEnergyPlus
.\dev.cmd reference -Mode Verify
.\dev.cmd build -NoRestore -RequireEnergyPlus
Pop-Location
```

To verify only the frozen Python fixtures from the current checkout, use
`dev.cmd reference -Historical -Mode Verify -HistoricalEnergyPlusRoot C:\EnergyPlusV24-2-0`.

Use `dev.cmd help` for command options. Build intermediates, diagnostics, and
simulations stay under `temp`; generated deliverables stay under `artifacts`;
reusable toolchains and local settings stay under `.tools`. Normal workflows
retain only useful recent diagnostics, and `dev.cmd clean -TempOnly` removes
the complete disposable tree.

## Maintainer contracts

The [upstream fix register](upstream-fix-register.md) records reproducible Python defects, their triggers, native handling and later upstream fixes.

- [Compatibility policy](compatibility-policy.md): declared port scope,
  historical baseline, evidence boundaries, and current limitations.
- [Building the documentation PDFs](documentation-build.md): repository-local
  Python/OODocs environment, runtime metadata extraction, generated reference,
  Food4Rhino worksheet, and the two version-bound PDF outputs.
- [Release checklist](release-checklist.md): clean-source, host, package,
  evidence, legal, and publication gates.
- [Weather provenance](publishing/weather-provenance.md): exact
  Climate.OneBuilding payload identity, citation, and address coverage.
- [Example maintenance](example-maintenance.md): canonical binary generation,
  Rhino-host round trips, runtime gates, and disposable evidence.
- [Food4Rhino publishing sheet](publishing/food4rhino.md): the single
  copy/paste surface for both future Food4Rhino App records.

## Co-located technical references

Implementation-specific documentation remains beside the system it describes:

- [Public example inventory and recipes](../../examples/README.md)
- [Packaging](../../packaging/README.md)
- [Icon generation](../../resources/icons/README.md)
- [Component catalog and PDF tooling](../../tools/documentation/build_user_guide.py)
- [Grasshopper definition generator](../../tools/example-definitions/README.md)
- [Grasshopper host smoke tests](../../tools/grasshopper-smoke/README.md)
- [Engineering compatibility runner](../../tools/compatibility-runner/README.md)
- [Historical Python reference](../../tools/python-reference/README.md)
- [Upstream tracker](../../tools/upstream-tracker/README.md)

The standard root [LICENSE](../../LICENSE), [NOTICE](../../NOTICE.md), and
[CHANGELOG](../../CHANGELOG.md) remain authoritative for legal and release
history. The GitHub release contract is exactly one Installer ZIP, the
user guide PDF, the Food4Rhino metadata PDF, and `SHA256SUMS.txt`, all bound to
the deliberately selected package version and matching repository tag. A local
candidate does not itself perform public publication; actual tag, GitHub
Release, Yak, and Food4Rhino actions remain independently recorded.
