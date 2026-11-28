# Upstream provenance

`main.lock.json` pins both `epsimple` and `idragon` 0.8.1 to
`03183298e7faac30a79c1345e3bbfd1aac295382` on `snu-bslab/EPlusSimple` main.
`data-hashes.json` binds the eight packaged CSVs and four GRM/GRR files
to the Git blob bytes of that revision. Run `dev.cmd reference -Mode Verify`
to check those copies and regenerate the Python reference outputs.

`main/` contains the active port map, compatibility exceptions, public symbol
inventory, scope decisions, matrix and evidence registry. The 25 Python files
declare 1,341 public symbols. Of the scope decisions, 204 carried forward
from the previous pin with the same path, name and upstream symbol hash.
The remaining decisions and behavioral evidence are reviewed against 0.8.1.
Run `dev.cmd upstream validate` for the classification counts. The release
gate reruns the behavioral assertions for every equivalence and exception.

`upstream.lock.json` and the sibling 0.7.0 registries preserve the paths and
hashes cited in the historical oracle fixtures. Their 990 executed assertions
belong to the previous port. See [the tracker](../tools/upstream-tracker/README.md)
and [the reference workflow](../tools/python-reference/README.md).

For the next update, fetch the upstream branch and stage the new lock, data
and registries with `dev.cmd upstream prepare-main`. See the
[PowerShell update procedure](../tools/upstream-tracker/README.md#updating-the-pin-from-main).

[Upstream changes since 0.7.0](https://github.com/snu-bslab/EPlusSimple/compare/847b01f68f438f560a986072bcaa7768fbf67897...03183298e7faac30a79c1345e3bbfd1aac295382)
