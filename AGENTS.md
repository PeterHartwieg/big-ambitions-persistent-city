# Persistent City

A Big Ambitions mod (C#) that keeps a persistent city of residents, journeys and traffic. It requires Real Life Overhaul (RLO) and is not released.

Before finishing run `python3 tools/test-focused.py`, `python3 tools/md-ban.py`, `python3 tools/docs-links/check.py`, and `python3 tools/pr-check.py <file with your PR description>`.

## Rig sessions only

- Only authorized rig sessions use the game, the rig, ModsLocal or the bridge; implementers do not.
- Diagnostic helpers create fixtures only in their named disposable FT cities on the owned rig, and restore preexisting rig files and preferences before releasing it. Fixture evidence is not release approval.
- Perf runs disable autosave in the isolated test profile before timing. Record the original setting, check it is off before each measured window (also after reload), and restore it at cleanup. A save inside a window invalidates the sample. Save profiling needs a separate, explicitly requested run.
