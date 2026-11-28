# Upstream provenance

`main.lock.json` pins both `epsimple` and `idragon` 0.8.2 to
`36bdd95bc4cba26ef95848f5c99d910f4646d33b` on `snu-bslab/EPlusSimple` main.
`data-hashes.json` binds the eight packaged CSVs and four GRM/GRR files
to the Git blob bytes of that revision. Run `dev.cmd reference -Mode Verify`
to check those copies and regenerate the Python reference outputs.

`main/` contains the active port map, compatibility exceptions, public symbol
inventory, scope decisions, matrix and evidence registry. The 25 Python files
declare 1,341 public symbols. The 233 scope decisions carried forward from
0.8.1 have the same path, name and upstream symbol hash. The 0.8.2 floor
average is checked against the corrected Python implementation.
Run `dev.cmd upstream validate` for the classification counts. The release
gate reruns the behavioral assertions for every equivalence and exception.

`upstream.lock.json` and the sibling 0.7.0 registries preserve the paths and
hashes cited in the historical oracle fixtures. Their 990 executed assertions
belong to the previous port. See [the tracker](../tools/upstream-tracker/README.md)
and [the reference workflow](../tools/python-reference/README.md).

For the next update, fetch the upstream branch and stage the new lock, data
and registries with `dev.cmd upstream prepare-main`. See the
[PowerShell update procedure](../tools/upstream-tracker/README.md#updating-the-pin-from-main).

[Upstream changes since 0.7.0](https://github.com/snu-bslab/EPlusSimple/compare/847b01f68f438f560a986072bcaa7768fbf67897...36bdd95bc4cba26ef95848f5c99d910f4646d33b)
