# Persistent City

A Big Ambitions mod (C#) that keeps a persistent city of residents, journeys and traffic. It works together with Real Life Overhaul (RLO) when that is installed, runs without it, and is not released.

Before finishing run `python3 tools/test-focused.py`, `python3 tools/md-ban.py`, `python3 tools/docs-links/check.py`, and `python3 tools/pr-check.py <file with your PR description>`.

## We are in development

No release exists and nobody depends on a save. Peter, 29 December 2026: "stop all of this overguarding". Any change can be reverted or rewritten later.

- Finished features ship switched on, in the compiled default and in `config/persistent-city.json`. A setting may turn one off; it is not a reason to ship it off. If a feature breaks when it is on, fix it.
- Merge finished work once its tests pass. Do not wait for in-game proof or for Peter's approval. Ask Peter only about real design choices.
- Anyone may change or delete existing code, tests, settings and docs for a good reason, whoever wrote them. Say why in the PR. Recorded decisions can be revisited too: if one stands in the way, propose the better option to Peter.
- Skip fallbacks, migrations, staged rollouts and caveats that only protect released users or old saves.
- Still protected: never commit or publish licensed game files, decompiled game code, secrets or save data, and never change Peter's own save files.

## Using the game

- Any session may run the game on its own cloud rig. The rigs on Peter's machines are shared: only the session assigned to a rig uses that rig, its ModsLocal and its bridge.
- Diagnostic helpers create fixtures only in their named disposable FT cities on the owned rig, and restore preexisting rig files and preferences before releasing it. Fixture evidence is not release approval.
- Perf runs disable autosave in the isolated test profile before timing. Record the original setting, check it is off before each measured window (also after reload), and restore it at cleanup. A save inside a window invalidates the sample. Save profiling needs a separate, explicitly requested run.
