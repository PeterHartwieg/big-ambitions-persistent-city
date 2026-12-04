# Persistent City

A Big Ambitions mod that keeps a persistent city of residents, journeys and traffic, and connects them to the player's food businesses. It requires Real Life Overhaul (RLO) and is not released.

`Core/` is pure simulation, `Persistence/` the save codecs, `Runtime/` the Unity and game calls, `Compatibility/` the only RLO access. Owner decisions in force are in the [register](docs/decisions/2026-11-10-city-direction.md); older records are in the tag `docs-history-2026-11-10` and are not required reading.

## Checks

Before finishing run `python3 tools/test-focused.py` (the classes in test files you changed plus the repo-rule tests), `python3 tools/md-ban.py`, `python3 tools/docs-links/check.py`, and `python3 tools/pr-check.py <file with your PR description>`. Do not run the full suite; the harness runs it once before merge. Never wait for other test runs.

## Slices

- Read this file, your plan row and the sections your task lists, then the code. Other docs only if the task names them. Find sections of long files with `grep -n` and read that range.
- Write no docs unless the task names the file. Evidence, perf numbers and in-game checks go in the PR description; the coordinator updates the roadmap and the rig checklist after merge. Plans are frozen.
- Write plainly. One qualification per claim; link evidence instead of restating caveats. Status words: planned, implemented, partial, stopped, verified by rig.
- In-game checks are batched for the next rig run and do not gate merge.
- Take cheap, safe perf wins and give their before/after numbers. Budgets are in `tools/perf-gate/contract-v2.json`; whole-frame timing is reported separately from mod work.
- Tests check invariants and interrupted journeys, not repeated formulas. Report offline checks separately from game evidence.
- Fix a problem or open an issue instead of leaving an excuse in the code.
- Implementers do not use the game, the rig, ModsLocal or the bridge. Do not change RLO or publish anything upstream. Do not ask about release or Workshop.

## Safety rules

- RLO: validate its contract, refuse to start on incompatible data, never silently make replacement identities.
- Refuse unreadable or out-of-bound saved data and keep it; never overwrite it. Change the save format in place.
- Reuse stable IDs and persist assignments. No identity change on pool reuse, reload, camera movement or a different update cadence.
- No decompiled game code, raw save files or credentials in Git.
- The detached food shadow stays hypothetical and never books native sales. The population has no economic effect unless the saved city owns a food scope.
- Eligible player food businesses are owned automatically; ownership transfers only at native accounting boundaries. Unsupported businesses stay native-owned. Never write rival finances. Never deploy to Peter's ordinary save.

## Rig sessions only

- Diagnostic helpers create fixtures only in their named disposable FT cities on the owned rig, and restore preexisting rig files and preferences before releasing it. Fixture evidence is not release approval.
- Perf runs disable autosave in the isolated test profile before timing. Record the original setting, check it is off before each measured window (also after reload), and restore it at cleanup. A save inside a window invalidates the sample. Save profiling needs a separate, explicitly requested run.
