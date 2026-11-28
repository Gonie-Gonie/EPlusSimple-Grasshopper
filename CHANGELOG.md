# Changelog

All notable changes to this project are documented here. Both products share
one release version. A repository tag must equal the deliberately chosen source
version exactly. The tag for version `0.2.0` is `v0.2.0`.

## 0.2.0

- Register both products' companion parameter libraries during ordinary
  Grasshopper startup so saved definitions resolve their typed parameters.
- Target EPlusSimple/IDragon 0.8.2 at `36bdd95b` and the official EnergyPlus
  26.2.0 Windows runtime (`4bd7a1f26f`). Refresh the developer SDK, Korean
  regulation/profile/weather data and the upstream reference workflow.
- Read the resource-based GRM format and resolve custom usage profiles,
  vintage/current regulation and explicit building-level system assignments.
- Run the upstream ideal-load demand model alongside annual use and include
  monthly demand, biomass and district energy in GRR results.
- Port steam and district systems, wind turbines, and the revised radiant
  floor and solar geometry through the existing model conversion.
- Preserve precision through monthly demand calculations and align domestic
  hot-water accumulation with EPlusSimple before GRR serialization.
- Correct the zone air-distribution field in EnergyPlus 26.2 IDF export when
  a schema is omitted and preserve assigned resources in first-use order.
- Accept signed photovoltaic azimuths between -360° and 360° in SimpleDragon.
  Single and batch simulations use the upstream electric radiant floor setpoint
  and recalculate results cached under the previous execution profile.
- Distribute positive radiant heat from water, steam and electric baseboards
  by zone surface area. Compare native output and upstream exports in nine
  EnergyPlus design-day runs. The zero-fraction GRM default is preserved.
- Preserve saved wires, parameter IDs and existing settings when earlier
  Grasshopper definitions reopen with the new optional inputs.

### Added

- Add an optional `GRR Path` input to `Run SimpleDragon`. A Run Button pulse
  writes either the newly completed or cached canonical GRR; a blank path keeps
  the result in Grasshopper without touching the file system.
- Add `SD Model Summary` for oracle-backed exterior envelope projections,
  weighted U-values, infiltration, lighting density, and weather metadata.
- Reduce `SD Model` to GRM, resolved Zones/Surfaces, JSON, and Diagnostics.
  Geometry provenance now follows typed GRM/GRR wires automatically into CSV
  Export, eliminating the public Map, Map Data, Area, and CSV Map input ports.

### Changed

- Replace `Window From Polyline` and `Door From Polyline` with the aligned
  `ID Window`, `ID Door`, and `ID GlassDoor` authoring components. Window and
  Door retain their existing component identities and behavior; GlassDoor uses
  InvisibleDragon's transparent Window domain route.
- Replace the generic `SD Opening` and its Type selector with fixed `SD Window`,
  `SD Door`, and `SD GlassDoor` components. Each opening now exposes only the
  inputs valid for its type while retaining direct ownership by one Surface.
- Reorganize the SimpleDragon tab into Construction, Geometry, Model,
  Simulation, and Analysis. Model now contains Profile and HVAC authoring,
  Simulation contains Run, artifact, CSV, and batch operations, and Analysis
  contains summaries, Data Trees, and plots.
- Make `SD Profile` a native packaged-profile selector with a usable default,
  removing the Panel-and-copied-text lookup loop.
- Remove the pre-release SimpleDragon Info component so normal canvases expose
  only modeling, simulation, and analysis operations.

## 0.1.2 — 2026-09-01

### Corrected

- Map deterministic compiler and PDB paths to the neutral `/_/` source root so
  packaged first-party assemblies do not expose a developer profile or checkout
  path.
- Make package verification inspect every first-party PE CodeView record and
  reject non-neutral drive-root, UNC, user-profile, or repository paths.
- Regenerate all eight Grasshopper definitions with the current `Dragons.*`
  assembly identity and exact release version, replacing stale pre-rename
  library metadata.
- Serialize both Rhino building examples in memory with neutral application
  metadata, preventing the output path and operating-system user from being
  embedded in the tracked `.3dm` files.
- Add host-side regression checks for Grasshopper library identity and version,
  absolute paths, and Rhino binary metadata on generation, validation, and
  round trip.

Version 0.1.2 is a lockstep patch for InvisibleDragon and SimpleDragon and
supersedes 0.1.1. Existing Yak versions are immutable, so corrected packages
use the new patch version rather than replacing the prior files in place.

## 0.1.1 — 2026-09-01

### Corrected

- Use `Dragons.*` for assembly, namespace, schema, cache, environment, and
  tooling identities; the repository account remains author and owner metadata
  only.
- Keep public weather documentation to the packaged TMYx provenance and
  deterministic verification behavior.
- Replace public ASCII workflow diagrams with four illustrated, captioned
  technical-manual figures and align the OODocs PDFs with the reference-manual
  layout.

### Added

- Add two independently installable Grasshopper products:
  InvisibleDragon, the C# port of the historical IDragon layer, and
  SimpleDragon, the C# port of the historical EPlusSimple layer.
- Support Rhino 7+ with a Rhino 7 `net48` payload and Rhino 8
  `net7.0-windows` / `net8.0-windows` payloads.
- Port deterministic materials, constructions, profiles, planar geometry,
  zones, IDD/IDF compilation, model conversion, and persisted Grasshopper
  domain values.
- Add full authoring paths for source and zone-side HVAC systems, cooling
  towers, ERVs, PV, direct Zone ownership, and SimpleDragon-to-InvisibleDragon
  conversion.
- Add composable `SD Opening`, `SD Floor`, `SD Ceiling`, `SD Wall`, `SD Zone`,
  and `SD Model` authoring
  values so opening/Surface/HVAC/ERV ownership is expressed by local wires
  without Zone/Face indices, assignment passes, or repeated model-catalog
  connections.
- Add direct `Run SimpleDragon` execution: a GRM enters and a GRR returns while
  Address/Vintage weather selection, InvisibleDragon conversion, IDF generation,
  EnergyPlus, IDD, EPW, runtime-cache, and temporary paths remain internal.
- Use direct Window/Door -> Surface -> Zone -> Model ownership wires in
  InvisibleDragon and Opening -> Surface -> Zone -> Model wires in SimpleDragon,
  with HVAC/ERV values connected directly to their owning Zone.
- Require each SimpleDragon Opening to own its Fenestration Construction and
  each SimpleDragon Surface to own its face geometry, opaque Construction,
  Boundary Intent, and Openings. Remove the direct Zone Brep and all duplicate
  Zone-level surface/opening defaults, and reject unannotated inner loops instead
  of inventing metadata.
- Represent opaque construction layers and managed simulation cases as typed
  values, so no authoring relationship depends on matching positions in two lists.
- Add `Compile InvisibleDragon`, a visible path-free EnergyPlus 24.2 compiler
  for standalone low-level InvisibleDragon model authoring.
- Add managed EnergyPlus 24.2 runtime preparation and simulation components,
  deterministic result/CSV handling, plots, DataTrees, and parallel batch
  research workflows. InvisibleDragon candidates carry the exact pinned
  EnergyPlus archive, while SimpleDragon candidates carry the exact pinned
  KoreanTMY archive and resolve addresses to cached executable EPW paths.
- Add eight genuine InvisibleDragon and SimpleDragon `.gh` definitions plus
  two named-Surface `.3dm` building models, generated by Rhino 7 and solved,
  saved, reopened, and round-trip checked in both Rhino 7 and Rhino 8.
- Separate the complex two-zone model-authoring example from the stable
  electric-radiator example used for the full managed
  `SD Model -> Run SimpleDragon -> GRR -> CSV` gate.
- Add independently branded Dragon icons, Yak archives, portable plugin ZIPs,
  package manifests, compatibility reports, and SHA-256 inventories.
- Add distinct illustration-derived icons for every public component and
  persistent parameter instead of sharing Grasshopper's default data icon.
- Add a reproducible repository venv and two-PDF OODocs workflow whose Python-native
  catalog reader and guide builder combine runtime-reflected metadata with
  detailed guidance and require exact In/Out coverage for every public component.
- Add one Food4Rhino publishing sheet containing copy-ready App fields, Yak
  connection values, platform labels, and upload assets for both separate Apps,
  plus a version-bound OODocs metadata PDF generated directly from that sheet.

### Development and verification

- Consolidate setup, build, reference, package, install, example, smoke,
  documentation, release, cleanup, icon, and upstream workflows behind the single
  `dev.cmd <command>` development entry point.
- Pin the historical EPlusSimple and IDragon 0.7.0 source commit for provenance
  and deterministic Python-oracle compatibility testing.
- Add reproducible `dev.cmd setup`, `dev.cmd build`, `dev.cmd reference`, and
  `dev.cmd package`
  entry points with local toolchains and disposable work routed below `.tools`
  and `temp` respectively.
- Add `dev.cmd release`, a clean/pushed-`main` local candidate gate that verifies
  the Python oracle, all production targets and tests, real EnergyPlus runs,
  the exhaustive PDF guide, tracked Grasshopper examples, package contents, and
  all six Rhino 7/Rhino 8 portable-package load scenarios.
- Assemble the GitHub attachment set containing exactly
  `Dragons-Grasshopper-0.1.1-Windows-Installer.zip`, the user guide PDF, the
  Food4Rhino metadata PDF, and `SHA256SUMS.txt`. The extracted installer uses
  only bundle-relative manifests, checksums, notices, and Rhino 7/8 Yak payloads.
- Separate external user documentation from development, evidence, release, and
  publishing procedures, and validate that hierarchy, its local links, and the
  Food4Rhino field contract during every `dev.cmd docs` run.

### Distribution status

- SimpleDragon includes hash-verified Korean TMYx weather data sourced from
  Climate.OneBuilding. The MIT code license and `hyeonggon.jo@snu.ac.kr` public
  support address are confirmed. `dev.cmd release` assembles and verifies the
  candidate but does not itself publish tags, GitHub assets, Yak packages, or
  Food4Rhino changes.
