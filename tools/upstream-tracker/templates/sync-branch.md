# Dragons upstream sync {{short_commit}}

Branch: `{{branch_name}}`

- Baseline commit: `{{baseline_commit}}`
- Candidate commit: `{{current_commit}}`

## Changed source review

{{change_checklist}}

## Impacted tests

{{test_checklist}}

## Required sync gates

- [ ] Stage the fetched commit, data, example files and compatibility registries with `dev.cmd upstream prepare-main`.
- [ ] Review upstream setup and runtime changes alongside the Python classes and functions.
- [ ] Apply the reviewed candidate to the sync branch, then regenerate the Python reference fixtures beneath `temp/`.
- [ ] Port reviewed behavior into InvisibleDragon or SimpleDragon code.
- [ ] Run focused unit and parity tests.
- [ ] Run semantic IDF comparison where applicable.
- [ ] Run EnergyPlus numerical comparison where applicable.
- [ ] Review every matching compatibility exception.
- [ ] Record newly accepted differences explicitly.
- [ ] Verify the committed pin and record the required symbol reverifications before release.
