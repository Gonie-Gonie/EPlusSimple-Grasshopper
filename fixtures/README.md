# Compatibility fixtures

`simple-dragon/0.8.1` contains byte-exact copies of the ASHRAE 140 modified and
Kitchen-Sink GRM/GRR example files at `upstream/main.lock.json`. The current
GRM uses the 0.8.1 resources and assignments schema. `upstream/data-hashes.json`
pins each copied file.

`simple-dragon/grm` and `simple-dragon/grr` hold the older ASHRAE pair used by
backward-compatibility tests. `reference/` contains both generations of Python
outputs. Regeneration writes to `temp/reference` before comparing reviewed files.
