# Compatibility

This chapter describes compatibility guarantees and limitations relevant to plugin users.

## Supported host matrix

Version 0.2.0 targets Grasshopper on Windows x64.

| Rhino host | Plugin target selected for that host | Status |
| --- | --- | --- |
| Rhino 7 / Grasshopper | .NET Framework 4.8 (`net48`) | Supported |
| Rhino 8.0 through 8.19 / Grasshopper | .NET 7 (`net7.0-windows`) | Supported |
| Rhino 8.20 and later / Grasshopper | .NET 8 (`net8.0-windows`) | Supported |
| Rhino 9 beta | None | Outside the 0.2.0 target |
| Rhino for macOS | None | Not supported |

The Rhino 8 package contains both Rhino 8 payloads so the host can select the
appropriate target. Rhino 7 and Rhino 8 may be installed on the same machine.
Each Dragon product has a host-specific Yak package and a portable package that
contains all supported Windows host variants.

InvisibleDragon and SimpleDragon are independent products built from the same
source version. They may be installed separately or together. When installed
together, use matching package versions; the shared compiled assemblies are
expected to be identical.

## Installed-plugin independence

An installed Dragon package does not require:

- Python or the repository's Python virtual environment.
- OODocs or any other Python module.
- The .NET SDK or Visual Studio.
- A machine-wide EnergyPlus installation.
- A user-supplied EnergyPlus executable or IDD path.

Rhino supplies the host runtime for the selected payload. The plugin uses
compiled .NET assemblies only. Python 3.12.7 and OODocs 1.3.0 are pinned for
repository documentation and compatibility work, not for Grasshopper use.

## EnergyPlus and weather baseline

The supported simulation runtime is EnergyPlus 26.2.0, build
`4bd7a1f26f`. InvisibleDragon packages carry the unchanged hash-pinned official
Windows runtime archive. The archive is verified before a per-user runtime is
prepared. A directory name alone is never accepted as proof that a runtime is
correct.

SimpleDragon packages carry the hash-pinned `KoreanTMY-v1` archive. Address and
Vintage select one of its Korean EPW records inside the canonical direct-run
workflow. Only the selected file is prepared and verified. A matching
InvisibleDragon installation supplies the EnergyPlus archive for an offline
first SimpleDragon run; without it, SimpleDragon may reuse a verified per-user
runtime cache or obtain the exact pinned official archive through its verified
network fallback.

Standalone InvisibleDragon intentionally requires one user-selected local EPW
through `ID Weather`. It does not infer weather from geometry or address.
EnergyPlus, IDD, runtime-cache, and temporary-work paths remain internal in both
products.

Version 0.2.0 uses EnergyPlus 26.2.0. Published releases retain
their bundled engine version as documented in their release notes.

## Historical engineering baseline

Version 0.2.0 follows EPlusSimple/IDragon 0.8.2 at `36bdd95b`.
The port's historical behavior baseline is EPlusSimple/IDragon 0.7.0 at exact
upstream commit:

```text
847b01f68f438f560a986072bcaa7768fbf67897
```

The reference workflow can reproduce either baseline. The paired engineering
tests run against the current target. The release tracker records which upstream
functions have also been verified individually.

The compatibility suite covers these workflows.

- GRM 0.8.2 resource references and existing GRM 0.7 files.
- Packaged construction, profile, climate, and weather data used by supported
  workflows.
- SimpleDragon model conversion and deterministic relationship generation.
- Typed InvisibleDragon model authoring and deterministic EnergyPlus 26.2 IDF
  compilation.
- Supported geometry, openings, interzone topology, HVAC, ERV, PV and wind.
- EnergyPlus 26.2 results and GRR values for the verified workflow set.
- Rhino 7 and Rhino 8 Grasshopper persistence and package loading.

The native Grasshopper interfaces intentionally use typed, immutable values and
ownership wires. Generated IDs may differ as text from historical in-memory
addresses; their definitions and reference topology remain significant.

The following are not compatibility promises for the Grasshopper products:

- Importing or calling the historical Python packages.
- Historical Python CLI output or commands.
- Excel/GREXCEL conversion and execution.
- pandas/DataFrame-linked mutation APIs.
- Python regex, callable, list-indexing, mutable-container, `shrink`, or
  `quick_map` behavior.
- A general editor for every EnergyPlus object, field, node, branch, or plant
  loop.

## Verified compatibility coverage

The native IDF writer accepts additional entries in extensible equipment
and branch lists automatically. A list of 81 zone equipment entries or
1,201 branch names needs a larger allocation in the Python implementation.
Both counts have been checked through native IDF validation, writing and
reopening. Extra fields on a fixed-length object such as `Version` are
still rejected.

`SD Model Summary` reports the area-weighted exterior floor U-value. For
current-regulation floors it uses the construction prescribed for the model's
current climate region. The explicit, vintage-regulation, and current-regulation
floor cases all match the EPlusSimple 0.8.2 summary property. For a regulated
floor with radiant heating or a wall with additional retrofit layers, the
upstream summary can differ from the U-value of the full assembly used in
the simulation.

Water, steam, and electric baseboards authored with a positive radiant fraction
assign radiant heat to the zone surfaces in proportion to their areas. The
people fraction is zero. EPlusSimple 0.8.2 leaves the receivers empty, which
EnergyPlus 26.2 rejects. The standard GRM conversion uses a zero radiant
fraction. The design-day comparison exercised all three types at 0.21.

The 0.2.0 compatibility suite compares 11 paired Python/C# engineering cases in
66 declared stages covering GRM cross-read, authored and expanded IDF,
EnergyPlus 26.2 execution, GRR values, and diagnostics. The host gates also
load, solve, save, and reopen the public components and examples in Rhino 7 and
Rhino 8. Package gates exercise InvisibleDragon alone, SimpleDragon alone, and
both products together.

These checks support the engineering behavior described here; they do not
promise historical Python import, call, container, CLI, Excel, pandas, or regex
compatibility or perform a publication. The release-notes and NOTICE chapters
record the current publication state and runtime-data provenance.

## Geometry abstraction and provenance

InvisibleDragon keeps authored planar vertices. SimpleDragon deliberately
reduces surfaces to its area, azimuth, height, boundary, construction, and
opening abstraction before generating deterministic InvisibleDragon geometry.
Consequently a converted face is valid simulation geometry, not a promise to
reproduce every original Rhino vertex.

The typed GRM and GRR Grasshopper values privately preserve generated entity
identity and source Rhino object/face provenance where available.
`geometry_map.csv` receives this context automatically and carries the entity,
topology indices, Rhino object, geometry fingerprint, and Grasshopper tree
path/index; `diagnostics.csv` additionally carries a Brep face index when the
diagnostic has one. Standalone GRM/GRR files intentionally do not store Rhino
session provenance. Users never supply these identifiers as relationship or
export inputs.

The InvisibleDragon Version component exposes its loaded product version and
pinned upstream commit. SimpleDragon product/core versions and run identity are
recorded in its CSV and batch manifests. Release manifests additionally bind
EnergyPlus executable, IDD, ExpandObjects, weather archive/file, shared
assembly, and package SHA-256 values.

## Product boundary compatibility

SimpleDragon owns the GRM, GRR, and SimpleDragon diagnostic values visible on
its canvas. Its direct runner performs conversion, IDF generation, weather
selection, and EnergyPlus execution internally. It does not require or expose
an InvisibleDragon Grasshopper type between `SD Model` and `Run SimpleDragon`.

The standalone InvisibleDragon boundary is intentionally different: the user
authors an `Energy Model`, compiles it to an IDF, verifies one local EPW with
`ID Weather`, and sends the IDF and opaque Weather value to
`Run InvisibleDragon`.

GRM and GRR exchange targets EPlusSimple 0.8.2. SimpleDragon also accepts
0.7 GRM and GRR files. Saving a model loaded from a legacy GRM preserves its
original layout.

## Known limitations

- Windows x64 is the only supported platform.
- Rhino 9 beta and Rhino for macOS are outside the 0.2.0 targets.
- Only EnergyPlus 26.2.0 build `4bd7a1f26f` is supported.
- SimpleDragon's packaged weather workflow is Korean-address based. An address
  must begin with a supported administrative-area prefix and Vintage must fall
  within that climate record's effective-date coverage. There is currently no
  public component that lists every supported address prefix.
- The canonical SimpleDragon direct runner does not accept an explicit EPW. Use
  standalone InvisibleDragon when user-selected weather is required.
- SimpleDragon converts Rhino surface geometry to its area-and-azimuth
  abstraction. Arbitrary original source vertices are therefore not preserved
  as a SimpleDragon model guarantee.
- Supported planar geometry is polygonal. Curved, non-planar, zero-area, and
  multi-face surface inputs are outside the authored workflow.
- Neither product exposes every EnergyPlus object or a full HVAC node/branch
  graph editor.
- `Domestic Hot Water` currently creates a typed InvisibleDragon value, but the
  public `Thermal Zone` and `Energy Model` inputs do not currently attach that
  value to the canonical executable model graph. Do not treat a standalone DHW
  component as simulated equipment in 0.2.0.
- `Run SimpleDragon` and `Run InvisibleDragon` each accept one data-matched
  simulation per component. SimpleDragon provides a separate managed batch
  workflow; use one runner per simulation for standalone InvisibleDragon.
- Successful managed runs clean their work directories. Failed and cancelled
  run directories are retained for diagnosis and can consume temporary storage
  until removed.
- SimpleDragon's automatic weather workflow uses the bundled, hash-verified
  Korean TMYx archive sourced from Climate.OneBuilding.

Review the release-notes chapter for the current distribution status before
sharing a package.
