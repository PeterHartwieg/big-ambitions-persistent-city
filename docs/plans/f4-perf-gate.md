# F4: an integrated 60 FPS experience gate

Plan of 9 November 2026, trimmed 13 November 2026. Refs [#91](https://github.com/PeterHartwieg/big-ambitions-persistent-city/issues/91). F4a to F4e are implemented; F4f, the gate run, is planned. The full plan, with the slice breakdown, file ownership and source citations, is at [`a3a6c8db8686f4382ac3cf941010e0b614e48805`](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/a3a6c8db8686f4382ac3cf941010e0b614e48805/docs/plans/f4-perf-gate.md). Decisions in force are in the [city direction register](../decisions/2026-11-10-city-direction.md).

## 1. Goal

On the declared test PC and settings, a full Persistent City runs at a steady 60 FPS through the busy parts of the day: morning commute, lunch, evening, midnight bookkeeping, a crowded street, a moving camera and the management screens. The city keeps its calendar pace while doing it, and no sale is lost because the computer was busy. Loading, reloading, skipping time and saving have their own limits and are measured on their own.

One frozen, versioned gate (`perf-gate/v2`, which superseded `perf-gate/v1` on 26 November 2026) measures presented frames, the complete Persistent City mod-work union, simulation lag and pace, and separate latency criteria, on declared fixtures and settings, against a matched dependency-only reference. It reports every unexplained stall as open evidence instead of attributing or dismissing it.

The standing per-slice rule does not change: **mod-work p95 < 5 ms, every mod-work spike ≥ 30 ms flagged, whole-frame timing reported separately** ([roadmap](../roadmap.md), AGENTS.md). F4 adds the experience gate on top of it. The [#128](https://github.com/PeterHartwieg/big-ambitions-persistent-city/issues/128) investigation stays separate; F4 supplies its attribution data (Decision 7).

**Native time skip and sleep, pending Peter decision on gate scope.** Rig 29d (Mac, build `3e8e9114`, 29 November 2026) measured a 377-minute native sleep that the rig's 110 s rest timeout cut short. Over 392 frames, mod work was 11.3815 ms p95 and 18.0307 ms max, with zero spikes ≥ 30 ms. Whole frames ran at 345.05 ms p95 and 3.51 FPS, about 285 ms each on average. Mod work was about 4% of a skip frame at p95 and 0.9% on average (2.68 ms mean). The 71 frames in the 07:00 hour before the confirmed wake had 5.4307 ms p95.

`PopulationRuntime.Update` was 1050 ms of that work, with 11.31 ms p95. The cost comes from the deliberate hidden-skip advance budget of 16 ms (`PopulationFrameBudget`, `Core/AccountingClock.cs`). In the matching population observation, route planning for events due in the skipped minutes took 392 of 420 ms. The accounting prefix was 0.016 ms p95. The budget and the 5 ms gate are unchanged. Persistent City reports these frames separately until Peter decides whether the 5 ms gate covers them. The ≥ 30 ms spike flag still applies.

**Street spike at 1x, rig 29e.** Rig 29e (Mac, build `d3d87a49`) flagged one 41.0205 ms mod-work frame in the street window, Unity frame 17542, about 07:24 game time. `PopulationRuntime.Update` had 40.9219 ms of self time and the whole frame was 76.8451 ms. Window p95 was 2.8657 ms. Persistent City's observation covering clock 3315.8 to 3334.0 reports a largest advance call of 8.726 ms with no garbage collection during it, so the spike was not population advancement or #128. Its planner scene search, discovery sweep and body-look sync counters are session totals and did not change in that window. The one-off that did happen there was the session's first moving own car: `ownCars` went from 0 to 1 and the car pool grew from 10 to 11 instances. A pool miss runs `PhysicalVehicles.Create` in one frame. That is a native car prefab `Instantiate` followed by up to four `GetComponentsInChildren` and `DestroyImmediate` strip passes. The next observation reused the instance and had no spike. This attribution is by elimination; the mod-frame phase recorder, which charges `physical_spawn_vehicle` separately, was not armed. No code changed for it. `Instantiate` cannot be split across frames, and pre-creating cars would move the same cost to another frame. Neither can be measured offline. The next street run should arm the phase recorder to confirm the vehicle-spawn share before a fix is chosen.

Out of scope: the #128 fix, movement authority (F2), save pause reduction (F7), native hook capability contracts (F8) and the offline acceptance entry point (F9).

## 2. Inventory snapshot at the plan's base (`c2fc1b0`)

`tools/perf-union-probe/test_check_scopes.py` reads the hook list below. The live inventory is `tools/perf-union-probe/ScopeInventory.cs`, checked against source by `check_scopes.py`.

- **Native hooks PC installs** (Harmony, verified at the base): `NativeCityClock` tick, accounting and ride prefixes/postfix (`Runtime/NativeCityClock.cs:70`, `:73`, `:82-83`); `NativeTravelPace.ObserveTickPostfix` (`Runtime/NativeTravelPace.cs:36`); `NativeFoodOwnership.AfterNativeTick` on `RunMainGameTick` plus its customer prefixes (`Runtime/NativeFoodOwnership.cs:57-58`, `:68`); `NativeFoodMarket.ResidentPrice` on `CitizenData.IsPriceAcceptable` (`Runtime/NativeFoodMarket.cs:138-139`); `AmbientPedestrians` spawn and state prefixes (`Runtime/AmbientPedestrians.cs:107-109`); `StationaryCrowds.SpawnPrefix` (`Runtime/StationaryCrowds.cs:32`); `ResidentInspector` input, camera and raycast guards (`Runtime/ResidentInspector.cs:79`, `:93-94`, `:105`); `PhysicalTrafficHooks` speed, crash, waypoint and selection hooks, a transpiler, and the `TrafficManager.FixedUpdate` prefix/postfix/transpiler/finalizer (`Runtime/PhysicalTrafficHooks.cs:46-88`); `PhysicalIntersections` set-active prefix and update postfix (`Runtime/PhysicalIntersections.cs:85-86`); `ResearchBilling.RunDailyPostfix` (`Runtime/ResearchBilling.cs:45`); `ResearchAgencyDialog.CampaignSettingsPostfix` (`Runtime/ResearchAgencyDialog.cs:72`).
- **The union timing probe.** The F4b probe in `tools/perf-union-probe/` replaced the E5b probe for gate timing; see its README.

## 3. Decisions

**Gate crowd, 26 November 2026.** Peter, 08:02 Europe/Berlin: "Gate it at 256 walkers and 64 cars." The official F4f declared crowd is 256 walkers, 64 cars and a 120 m radius; every primary window runs at it. If 256/64 misses the budgets, the run comes back with numbers; the crowd is never dropped, and caps or budgets are never lowered to pass. Q6 is option A, Decision 1: a focused foreground window at 1920×1080 Low, the player at High priority and a PresentMon-class presentation trace. Contract `perf-gate/v2` carries the crowd and the density floor; the budgets are unchanged. Up to 6 November the gate crowd was 48/24, and those measurements stay as recorded. [Decision record](../decisions/2026-11-10-city-direction.md#f4-gate-crowd-26-november-2026).

### Decision 1: one declared reference machine and settings

The 60 FPS claim applies to one declared configuration: the owned Windows rig PC and the settings below. The report header records the CPU, GPU, RAM, OS build, GPU driver, display refresh rate and Windows power plan as read on the day; the plan does not assume any of them.

- **Primary settings:** 1920×1080, the game's Low preset, vsync off, frame cap 90. This matches the 30 October campaign, so the dependency-only numbers can be compared with it. A cap above 60 shows headroom; vsync off keeps presented intervals tied to work instead of refresh timing.
- **Report-only arm:** the same evening window at the High preset, recorded for information but outside the pass/fail verdict. Q1 asks whether the claim should cover more settings.
- **Foreground, focused, at High priority.** The 6 November runs were in background `-rig-test` mode at about 30 fps and BelowNormal priority by default; neither represents play. Gate windows need a focused foreground window at the declared resolution (pending RIG-FOREGROUND) and the player at High priority with the CPU contamination sampler on (pending RIG-PRIORITY, the 6 November rig follow-up).

### Decision 2: fixtures and declared loads

Fixture specs are in `tools/perf-gate/fixtures.json`:

- **FT-F4-Declared:** a fresh city aged to day 3 (F5g fill at its targets, exactly 1000 residents and about 2000 visitors in total) with three staffed and stocked player food shops and the F6 economy at defaults. Main gate fixture. The resident count is `CityBalance.CityResidentTotal` since GR-5 #246: new cities fill to `HousingPolicy.CityTarget`, the smallest of 90 % housing fill, 1000 and `MaximumResidents`, and the live city also counts unrentable homes, so the cap applies. Post-GR-5 live Player.log readback in [the rig checklist](../rig-checklist.md) reads `1000 residents, 2000 visitors` after fill. The earlier 957 was 90 % of the captured 1064-bed rentable-only inventory (F5h); it stays the reference for `EconomyFixture`, F9's reference cities, F7's representative checkpoint and the evidence recorded before GR-5. F5h's split of about 1,020 commuters and 576 pool members is not a current expectation.
- **FT-F4-Stress10k:** about 10,000 persisted persons. Judged on M1/M2 and S1/S2 only. Deferred: new cities cap at `CityResidentTotal` = 1000 and no player-facing or FT setting raises the persisted population, so `pc-stress-10k@1` cannot be produced. The arm stays report-only and deferred until a product decision names and bounds a population-count setting or declines the arm. It is not needed to seal FT-F4-Declared or FT-F9 or to run the Declared windows.
- **Fastest-traveller arm:** FT-F4-Declared at `GameClockFactor = 1`, at native speeds 1–3 with bodies, then speed 6 and a time-machine skip. Judged on the S rows.
- **Declared crowd:** `pc_config_defaults` in `fixtures.json`, applied to every candidate process: `MaximumPedestrians` 256, `MaximumVehicles` 64, `PhysicalRadiusMetres` 120 (the top of the product's 1–256 and 1–64 limits; the shipping default stays 96/24). There is no separate caps arm.
- **Dependency-only reference:** the same checkpoints with Persistent City removed and every other mod unchanged, from a disposable copy that is never saved, with the probe in reference mode.

"Fastest-traveller city" is interpreted here as the fastest calendar pace the player can configure; the task did not define it further. The movement state is whatever has merged when the batch runs. The final gate verdict (F4f) needs F2d merged, so that body cost reflects cars following the kernel. Until then, windows are labelled `movement=pre-F2d`, and their verdict counts only as a baseline.

### Decision 3: windows, scripts, warm-up, samples and invalidation

**Windows** (start times and repetitions in `fixtures.json`): W-morning 07:00–08:30, W-lunch 11:45–13:15, W-evening 17:45–19:15, W-midnight 23:30–01:00, and W-accounting, the native hour rollovers inside W-lunch and W-evening with the owned shops open. At speed 1 and factor 1/3 a game minute takes about 3.3 real seconds. W-idle is not a gate window since 29 November 2026; the decision is under [Chunked execution](#chunked-execution).

**Camera and route scripts**, each a fixed step list driven by the rig from the window's checkpoint:

- **S-stationary:** the player stands at a kerb point by an owned shop, off walking lines (the F2 plan's check 1 placement).
- **S-path:** a continuous camera path along a dense street and through a quiet district and back, at walking pace (RIG-VIEW `camera look_at` along waypoints).
- **S-sweep:** FT `teleport` across six kerb points 200 m apart, 10 game minutes each (the F2 plan's check 3 sweep). Evening only; it measures acquisition and release churn.
- **S-drive:** the player drives the owned car along a fixed route through the dense street (pending RIG-DRIVE, also requested by F2).
- **S-manage:** the Ctrl+F8 panel open, the resident inspector opened on three residents, then native management screens (business overview, staff, inventory) opened and closed in a fixed order (pending RIG-UI-SCRIPT; the 6 November run reported these as NEEDS-INPUT).

**Reference arm.** Removing Persistent City also removes `NativeCityClock.TickPrefix`, which multiplies ordinary native ticks by `GameClockFactor` (`Runtime/NativeCityClock.cs:94-98`; "ordinary" means active, not loading and no time machine running, `:51-52`). Without a correction the reference would run three times as many game minutes per real second as the candidate at factor 1/3, so its windows would carry a different calendar workload. The reference therefore runs with the F4b probe in **reference mode**:

- **Pace shim.** The probe installs its own prefix on `GameManager.RunMainGameTick(float)` with the same rule: while the game is not loading and no time machine is running, a positive, finite delta is multiplied by the declared factor of the matched candidate arm (1/3, or 1 for the fastest-traveller arm). It runs no Persistent City simulation and no calendar holds, so the reference gets the declared *unheld* pace. The shim is rig-only, like the rest of the probe. It is the only probe action that changes native state, and the report header records it.
- **Readiness.** A reference window starts when the native load has finished, the pace shim reports active, and 60 further real seconds have passed. Persistent City readiness, the accounting text, PC scope coverage and `AccountingDiagnostics` do not apply and are marked `n/a` in the reference's receipts. Autosave, contamination, priority, focus, settings read-back, presentation-trace coverage and the probe's frame-export flags (overflow, cross-frame, error) still apply.
- **Matched coverage.** P4 is computed only for a reference/candidate pair whose windows start at the same checkpoint minute and cover the same game-time span within ±1 game minute, and whose reference pace (game minutes per real second, from the probe's per-frame clock reads) is within 2 % of the declared unheld pace. Candidate holds make the candidate's real duration longer; that difference is reported under S3, not hidden in P4. A pair that fails matching is reported, and its P4 is `not established`.

**Interleaving.** For each window × script, the rig runs reference and candidate in ABAB order from the same checkpoint: two repetitions per build, four for W-evening and W-morning. Each run loads the checkpoint, so builds see the same city state.

**Warm-up.** After a load, timing starts only when Persistent City reports simulation ready, the accounting text no longer says the calendar is held, and 60 further real seconds have passed. Those frames are discarded. The first window of each game process is discarded entirely (Mono JIT and asset streaming).

**Sample size.** Each measured window lasts at least **300 real seconds of clean frames** (18,000 frames at 60 FPS, so p99 then rests on at least 180 tail frames). The minimum is real duration, not a frame count: a complete window with fewer frames because the build ran slower is judged on P1/P2 like any other, and fails them if it is slow. Only an aborted window, or one invalidated by a receipt, is "short"; it is reported and does not count.

**Density validity.** A window counts toward the dense-street criterion only if, during S-path's dense segment, median observed bodies are at least 192 pedestrians (0.75 × 256) and 32 cars (0.5 × 64), read from the 60-second physical diagnostics and RIG-VIEW `screen_pos list`. The 6 November log shows cars ≤ 7 in a fresh city ([f5f-1](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/docs-history-2026-11-10/docs/checks/rig-2026-11-06-results.md)), so dense car load may not be reached. If it is not, the window is reported as "not dense" and I4's dense-traffic part stays unestablished. Lowering the threshold does not make it pass. Not-dense windows stay valid for their other rows. Before 26 November the floor was 36 pedestrians and 12 cars (0.75 × 48, 0.5 × 24) and 256/64 was a report-only W-evening arm; that arm is retired because the primary matrix now runs at 256/64.

**Run budget.** The core matrix (6 windows × S-stationary and S-path × 2 builds × 2–4 repetitions, plus S-sweep, S-drive and S-manage in W-evening) is about 50 windows of 8 real minutes including load and warm-up: roughly 7 hours of locked rig time, plus the stress, fastest-traveller, latency and soak checks.

**Invalidation.** A window is invalid, kept in the report and excluded from the verdict, if any of these receipts fails:
- autosave: the original setting is recorded once, off before each window (also after every reload), no save callback inside the window (`SaveEpochDiagnostics.sequence` unchanged across it), restored at cleanup;
- no task-owned or foreign dotnet build or test was active (the 6 November sampler);
- player at High priority, window focused, declared resolution, preset, cap and vsync read back;
- the probe reports complete coverage (Decision 5) with no overflow, cross-frame, off-main or error flags;
- the presentation trace covers the whole window (Decision 6).

### Decision 4: frozen thresholds, `perf-gate/v2`

The rows M1–M4, P1–P4, S1–S5, L1–L4 and R1 and their pass values are frozen in `tools/perf-gate/contract-v2.json`. Changing a value needs a new contract version and a decision. v2 (26 November 2026) changes only the declared crowd (256/64/120) and the density floor (192 and 32) from `contract-v1.json`, which stays as the frozen historical record; every row value is the same. Without `--contract`, the analyzer judges every native export against v2 and refuses any other header version. The one exception is the offline pre-gate (F4e): its `source=offline` exports still declare `perf-gate/v1` and are judged against v1 until F4e moves to v2. Historical native analysis against v1 needs an explicit `--contract`. Percentiles are nearest-rank over every clean frame of one window. Pooled figures pool raw frames across windows of the same condition. The gate never averages percentiles and never takes a percentile of percentiles.

Reading the rows:

- **P1/P2 are the 60 FPS claim; P4 is Persistent City's share of it.** If the dependency-only reference itself misses P1 or P2 on the declared machine, the report says "60 FPS not established on this machine (native baseline)". The verdict then rests on P4 and the M rows, and nothing is attributed to Persistent City without evidence. The 30 October reference p95 of 13–14 ms leaves about 2.7 ms below 16.7 ms, so P4's 1.5 ms is the budget Persistent City may use.
- **Component savings are not frame improvements.** A slice that lowers a component's time reports that in its perf file. Only a matched P4 change counts as a whole-frame improvement.
- **Stress and report-only arms** (FT-F4-Stress10k, deferred, and the High preset) are judged on M1/M2 and S1/S2 only. Their other rows are recorded.
- **Save** is not a row. Gameplay windows contain no saves. Save pause criteria are F7's section 3.1 budgets, measured in F7's save-specific campaign (G12).
- **Why these numbers.** M3/M4 bound the tail and the total that M1 lets through: on 6 November the advancement mean was 0.12–0.44 ms, and the 30 October union p95 was 1.26 ms. S3's 1 % and 3 s keep holds unnoticeable at normal speed. S5's limits are the Q2 default. L2 takes F7's frozen native main-thread budget unchanged, so the two plans never hold two values for one measurement. L1, L3 and L4 are first values set from the 6 November start-up observations; they are frozen in v1 and carried unchanged into v2 like the rest.

### Decision 5: the complete union, measured from outside the product

The gate's mod-work is the nested union of every Persistent City entry point that runs on the main thread, measured by the rig-only F4b probe (`tools/perf-union-probe/`). It is never packaged and adds no Runtime code. Its README holds the scope rules, records and limits.

- **Fail closed.** Every PC prefix, postfix, finalizer, message, event handler and transpiler helper gets an inclusive timing scope. Transpiled methods are `untimed-transpiled`. An unexpected or unbindable PC patch makes coverage incomplete, and the gate refuses the window. `check_scopes.py` fails when source and `ScopeInventory.cs` differ.
- **Components** are nested sub-scopes for attribution only, never summed or subtracted. A method the probe cannot patch is `component-unbound`; the union stays authoritative.
- **Per frame:** Mono GC count, QPC timestamp of the frame boundary (for the presentation join), save callbacks and scene loads.
- **Calendar holds per tick.** One-second `AccountingDiagnostics` samples miss short holds, so the probe records every native tick around `NativeCityClock.AccountingPrefix`. A tick is held only when a held counter rose; `AccountingLimited` alone is a boundary clip, kept out of S3 and S4. Hold and resume events carry `carried-in` and `ongoing` flags at window edges. S2–S4 come from these records.
- **Reference mode:** Persistent City absent; only the pace shim and frame, GC, QPC, save and scene recording. PC-specific fields are `n/a`.
- **Limits** reported in every window: the union includes nested probe cost; `observerMs` measures only part of it; native work that PC forces inside a scope stays in that scope; native work outside PC scopes is not mod-work.

### Decision 6: presented frames and CPU/GPU evidence from a system trace

The rig records presentation with a Windows ETW presentation trace (a PresentMon-class capture; the tool choice is the rig's, pending **RIG-PRESENT**). It gives each present's QPC time, the interval between displayed frames, and, where the tool reports them, GPU busy time and CPU wait. The probe's frame boundaries carry QPC timestamps, so F4c joins the trace to probe frames by time without new game hooks. Whether the game's Unity build exposes `FrameTimingManager` data is not established and is not assumed. Process CPU and per-thread CPU time come from the same trace or from the rig's existing load sampler. The report states whether each frame looks CPU-bound or GPU-bound only when the trace provides GPU busy. Otherwise the field is `unknown`.

### Decision 7: stall attribution, with unexplained stalls kept open

Every presented interval ≥ 50 ms, and every probe whole-frame interval ≥ 50 ms, gets one or more classes, each with its evidence:

| Class | Evidence required |
| --- | --- |
| `pc-union` | PC union mod-work in that frame ≥ 50 % of the frame's excess over the window's reference p50; component and slowest unit named |
| `gc` | Mono GC count rose in that frame (probe) |
| `save-load-scene` | Save callback, load or scene-load flag in that frame (excluded from clean windows by definition; listed when found) |
| `native-frame` | RLO's frame diagnostics in Player.log name a long phase in that frame (the 6 November stalls coincided with long `UpdateRectTransform`/`LateUpdate` frames there), or the trace shows the time in game threads outside PC scopes |
| `gpu-present` | Trace shows GPU busy or present queueing covers the interval |
| `reference-rate` | The dependency-only arm has stalls of the same size at a similar rate in the matched window |
| `unattributed` | None of the above. Kept as open evidence with its frame, game minute, condition and raw numbers; never counted for or against Persistent City |

Rules: a frame may carry several classes, and the remainder (whole frame − PC union) is never attributed to PC. The 6 November record already does this ("Not attributed to PC"), and F4c makes it mechanical.

**#128.** Advancement spikes are mod-work and appear in the M2 list. The probe gives each M2 frame its component times and, for every `AdvancePopulation` call ≥ 30 ms, the duration, GC delta and optional-stop read time. The 60-second summary's slowest-unit fields describe only each observation's maximum call; the report attaches them to the one M2 frame that matches it and never copies them to another spike. Any field the probe could not bind is `unknown`, not inferred. F4 does not fix #128; it hands that investigation every evening and morning M2 flag with this attribution.

### Decision 8: report format and provenance

F4a's analyzer writes `perf-gate-report/v1` as JSON plus a generated Markdown summary:

- **Header (all required, or the report is refused):** source commit, PersistentCity.dll SHA-256, probe DLL SHA-256 and expected-scope list hash, game build, complete mod set with hashes, rig commit and overlay, machine fields (Decision 1), settings read back, PC config keys in effect, fixture names and provenance hashes, contract version, movement state label, and the list of active rig capabilities and their versions. The PC config keys in effect come from one Player.log line. The mod writes it at startup once the configuration passes validation, before any city loads (so the `pc_config keys in effect` step right after launch can read it), again at each city activation, and in `pc capability status` while a city runs: `pc_config in effect: GameClockFactor=<g> PhysicalEnabled=<true|false> MaximumPedestrians=<n> MaximumVehicles=<n> PhysicalRadiusMetres=<g> InteriorMaximumPedestrians=<n> InteriorMaximumVehicles=<n>`, space-separated, invariant culture, shortest round-trip doubles (`0.3333333333333333`).
- **Invalidation receipts** per window (Decision 3).
- **Per-window table:** condition, script, build, repetition, frames, M1–M4, P1–P3, reference and delta (P4), S rows, density fields, body counts, GC count.
- **Verdict per row:** `pass`, `fail` or `not established` (missing capability, invalid windows or native baseline), with the reason. The overall verdict is `pass` only when every primary row passes in every primary window.
- **Spike list (M2)** and **stall table** (Decision 7).
- **Offline and native results stay apart.** F4e's offline pre-gate writes the same schema with `source=offline`. The analyzer refuses to mix offline and native windows in one verdict.

### Decision 9: what F4 does not add

No new Runtime telemetry; no change to frame budgets, caps, radius, clock factor default or event order to pass the gate; no save inside a gameplay window; no claims about the native game beyond the reference arm's numbers.

## 4. Slices

| Slice | Scope | Status |
| --- | --- | --- |
| F4a | Contract and analyzer, `tools/perf-gate/` | implemented |
| F4b | Complete union probe, `tools/perf-union-probe/` | implemented; native check G2 pending |
| F4c | Presentation trace and stall attribution, `tools/perf-gate/` | implemented |
| F4d | Batch flow and fixture specs, `tools/perf-gate/make_gate_flow.py` | implemented |
| F4e | Offline pre-gate, `tools/perf-gate-offline/` | implemented |
| F4f | Gate run record: import the batch's report, record verdict, spikes, stalls and open items | run recorded, verdict: G1 passed, full gate not established ([28e evidence](../rig-checklist.md#rig-28-nov-e-pc-f4f-g1-only-re-run-for-389)) |

F4f's final verdict needs F2d merged (F2e preferred), so body cost reflects cars following the kernel. A batch before that is a labelled baseline. No F4 slice edits Core, Persistence or Runtime, or changes the save format.

## 5. Open questions

Only product decisions are listed. Work proceeds on the recommended default.

1. **Which graphics settings should the 60 FPS promise cover?** Recommended default: 1080p at the Low preset on the test PC. High is measured and reported, but not promised.
2. **When you fast-forward through a busy hour, may the city slow the clock so nobody misses a meal or a shift?** Recommended default: yes. A busy hour may take up to twice as long as normal, and a whole day at most a quarter longer. Nothing is skipped, and at normal speed you should not notice it.

All other choices in this plan are technical and recorded in section 3.

## 6. Risks

- **The native baseline may not hold 60 FPS.** P1/P2 then read `not established`, and Persistent City is judged on P4 and the M rows.
- **Dense car load may not occur** in a fresh city (cars ≤ 7 on 6 November). The window is reported as not dense; thresholds and caps are not changed to pass.
- **Rig blockers** (RIG-SHOPFIX, RIG-UI-SCRIPT) can leave G7, G8 and G13 `not established`. The report names the missing capability per row.
- **Fast-forward pace** may run near Q2's limit (offline F5h needed 1.53× the frames of an unheld clock). A G9 failure is a scheduler fix, not a relaxed threshold.

## 7. In-game checks for the batched rig

Every check runs on the headless agent rig in a named disposable FT city (FT-F4-Declared, FT-F4-Stress10k or a disposable copy of their checkpoints), never in Peter's ordinary save. Autosave is recorded, disabled in the isolated profile, verified off before every window and after every reload, and restored at cleanup; a save inside a window invalidates it. The player runs at High priority in a focused foreground window. Preexisting rig files and preferences are restored when the rig is released. No check is left to Peter, a playtest, a manual console session or a visual check by hand. Every timed check reports through F4a's analyzer against `contract-v2.json` (`perf-gate/v2`), the version the generated flow writes into the run header.

1. **G1 — Preflight and declared configuration.** Setup: the rig PC at the start of the batch. Steps: read and record the machine fields, set and read back 1920×1080 Low, vsync off, cap 90; record autosave, disable it, verify off; start the dotnet contamination sampler; raise the player to High. Expected: every Decision 8 header field filled; any missing field stops the batch before timing. **rig-automated (existing capability: `rig flow run` autosave guard and health `autosave_disabled`, RIG-MODSET; pending capability: RIG-FOREGROUND (focused window, resolution, preset, vsync and cap set and read back), RIG-PRIORITY (High priority and contamination sampler as a flow step)).**
2. **G2 — Union coverage and probe overhead.** Setup: FT-F4-Declared at 07:00, no business selection. Steps: `arm` the F4b probe; read `status`; run 2 real minutes with the probe measuring and 2 without (probe disarmed), interleaved twice. Expected: every expected scope bound and `check_scopes.py`'s list equal to the probe's bound list; transpiled methods listed as `untimed-transpiled`; no overflow, cross-frame or off-main flags; probe overhead (`observerMs` share and the presented-frame p95 difference between armed and disarmed) recorded. **rig-automated (pending capability: RIG-PERF-UNION, the F4b probe staged through the existing RIG-MODSET transaction with export through the existing rig ops extension convention).**
3. **G3 — Presentation trace alignment.** Setup: as G2. Steps: start the RIG-PRESENT trace, run a 5-minute S-path window, stop both, export. Expected: F4c joins at least 99 % of probe frames to presents; trace covers the window; GPU busy present or explicitly `unknown`. **rig-automated (pending capability: RIG-PRESENT).**
4. **G4 — Declared-load matrix, matched.** Setup: FT-F4-Declared checkpoints at each Decision 3 window start, and the dependency-only reference from the same checkpoints. Steps: for W-morning, W-lunch, W-evening and W-midnight × S-stationary and S-path, run the ABAB order with the warm-up and sample rules. Expected: M1–M4, P1–P4, S1–S4 per window as frozen; every M2 flag and every stall classified. **rig-automated (existing capability: RIG-MODSET reference arm, FT `load`/`time`/`teleport`, RIG-VIEW `camera`; pending capability: RIG-PERF-UNION, RIG-PRESENT, RIG-FOREGROUND, RIG-SHOPFIX for the owned shops in the fixture).**
5. **G5 — Dense streets and bodies.** Setup: W-evening checkpoint. Steps: S-path and S-sweep candidate and reference windows at the declared crowd (256/64/120). Read body counts from the physical diagnostics line every 60 s and `screen_pos list` every 10 s. Expected: density validity recorded against 192 pedestrians and 32 cars; P and M rows for valid windows. **rig-automated (existing capability: RIG-VIEW `camera`/`screen_pos`, FT `teleport`; pending capability: RIG-PCCONFIG `MaximumPedestrians`/`MaximumVehicles` rows as requested by the F2 plan, RIG-PERF-UNION, RIG-PRESENT).**
6. **G6 — Driving.** Setup: W-evening checkpoint with the owned car parked near the dense street. Steps: S-drive in both builds, ABAB. Expected: P and M rows; body counts. **rig-automated (pending capability: RIG-DRIVE, requested by the F2 plan; RIG-PERF-UNION, RIG-PRESENT).**
7. **G7 — Management UI.** Setup: W-lunch checkpoint, player inside an owned shop. Steps: S-manage in both builds (the Ctrl+F8 panel is a Persistent City screen, so the reference arm runs the native screens only). Expected: P and M rows; `OnGUI` and inspector-guard scopes reported as components. **rig-automated (pending capability: RIG-UI-SCRIPT, scripted pointer and keyboard in a locked session; RIG-PERF-UNION, RIG-PRESENT).**
8. **G8 — Accounting peaks.** Setup: FT-F4-Declared with the three owned shops staffed, stocked and open. Steps: W-accounting windows across two native hour rollovers at lunch and evening, and W-midnight. Read `AccountingDiagnostics` each second. Expected: S1 = 0 misses; M2 flags around `AfterNativeTick` and posting units listed with components; P rows. **rig-automated (pending capability: RIG-SHOPFIX, a complete staffed and stocked food shop built natively, blocked on 6 Nov by refused rental and equipment placement; RIG-PERF-UNION, RIG-PRESENT).**
9. **G9 — Fastest-traveller pace.** Setup: FT-F4-Declared checkpoint at 06:00 with `GameClockFactor = 1`. Steps: (a) one game hour each at native speeds 1, 2 and 3 with bodies, then 4 game hours at speed 6, then a time-machine skip of 120 game minutes; (b) from a second copy of the checkpoint, one complete game day (06:00 to 06:00) at native speed 3 with bodies, the declared speed for the daily criterion; (c) the same game day in the dependency-only reference with the pace shim at factor 1 and speed 3. The unheld-clock denominator is (c)'s measured real duration, cross-checked against the shim's game minutes per real second. The probe's hold/resume events are recorded throughout. Expected: S1 and S2 in every segment; S5's per-hour limit for every game hour of (a) and (b); S5's per-day limit (≤ 1.25 × the denominator) for (b); held time and longest hold per game hour; M rows in the speed 1–3 segments. **rig-automated (existing capability: FT `time`, RIG-WEEKS `time_machine`; pending capability: RIG-PCCONFIG `GameClockFactor`, RIG-PERF-UNION).**
10. **G10 — Startup, reload and skip latency.** Setup: FT-F4-Declared saved at 06:00 (saved outside any window). Steps: cold process start and load; fresh-process load; in-session reload; `skiptime 120m` in both builds. Read F7a's activation diagnostics and the accounting text. Expected: L1–L4. **rig-automated (existing capability: FT `load`/`save`/`time`/`state`, F7a diagnostics through FT `state`; pending capability: RIG-PERF-UNION for the activation frame).**
11. **G11 — Stall attribution and #128.** Setup: the outputs of G4–G9 and G14. Steps: run F4c's classifier over every presented and whole-frame interval ≥ 50 ms and every M2 flag; pull RLO frame-diagnostic lines, the probe's per-call advancement records and the fix-128 summary lines for the same observations. Expected: every stall has a class; `unattributed` stalls listed with frame, minute and condition; every evening and morning M2 flag carries its component times and, for advancement calls, the probe's GC delta and optional-stop ms; the summary's slowest-unit fields appear only on the frame that matches each observation's maximum, and every other per-frame field the probe lacks is `unknown`. **rig-automated (existing capability: Player.log collection in `rig flow run`; pending capability: RIG-PRESENT, RIG-PERF-UNION).**
12. **G12 — Save-specific segment (separately requested).** Setup: requested explicitly by the coordinator as its own segment of the batch, never mixed with G4–G11 windows. Steps: F7 plan section 7 checks 1–8 on FT-F4-Declared (1000 residents) and F7's 957-resident representative checkpoint, which is a separate F5h-sized city, not FT-F4-Declared. Expected: F7's section 3.1 save budgets reported; F7 check 2's phase table is the input to the F7e build decision. **rig-automated (existing capability: `rig flow run`, FT `save`/`console`; pending capability: RIG-SAVEPROF, RIG-SAVETYPES, as requested by the F7 plan).**
13. **G13 — Scripted management session on the measured candidate.** Setup: the exact candidate build measured in G4, on FT-F4-Declared at 10:00. Steps: 20 real minutes at speeds 1–3 of a fixed management script: check the Ctrl+F8 panel, open the inspector on a regular, change a price at an owned shop, open staff and inventory screens, drive to a second shop, return. Record the gate for the whole session. Expected: P1–P3 and M1–M4 hold across the session; every scripted action is acknowledged by a native or PC state readback; S1 = 0. **rig-automated (pending capability: RIG-UI-SCRIPT, RIG-SHOPEDIT price edit, RIG-DRIVE, RIG-PERF-UNION, RIG-PRESENT).**
14. **G14 — Soak.** Setup: FT-F4-Declared at day 3, 06:00. Steps: 3 game days at speed 3 with S-stationary, probe measuring; read managed heap size after a forced GC once per game day (probe action, outside windows, diagnostic frames). Expected: R1; M1 per game day; S1/S2 throughout. **rig-automated (existing capability: FT `time`; pending capability: RIG-PERF-UNION with the heap read).**
15. **G15 — Stress city (deferred).** Deferred with FT-F4-Stress10k (Decision 2) until a product decision names and bounds a population-count setting or declines the arm; report-only, and the batch runs without it: the generated flow schedules no G15 window. Setup: FT-F4-Stress10k. Steps: G4's W-morning, W-evening and W-midnight × S-path, candidate only. Expected: M1/M2, S1/S2; other rows recorded. **rig-automated (pending capability: RIG-PCFIX `pc-stress-10k@1`, RIG-PERF-UNION, RIG-PRESENT).**

### Rig capability requests (PeterHartwieg/big-ambitions-agent-rig)

- **RIG-PERF-UNION:** stage, arm, measure, stop and page-export the F4b probe through the existing RIG-MODSET transaction and rig ops extension convention; also requested by F7 check 9 and E5d check 6. G2, G4–G11, G13–G15.
- **RIG-PRESENT:** start and stop an ETW presentation trace bound to the game process, with QPC timestamps and GPU busy where available; export CSV with the flow evidence. G3–G8, G11, G13, G15.
- **RIG-FOREGROUND:** focused foreground window at a declared resolution, preset, vsync and frame cap, set and read back. G1 and every timed check.
- **RIG-PRIORITY:** player priority High and the dotnet contamination sampler as flow steps (the 6 November follow-up). G1.
- **RIG-SHOPFIX:** a complete staffed and stocked food shop built natively in a fresh head city (blocked on 6 Nov). G4, G7, G8, G13.
- **RIG-UI-SCRIPT:** scripted pointer and keyboard input in a locked session for panels, inspector and native management screens. G7, G13.
- Shared with other plans: RIG-PCCONFIG rows (`GameClockFactor`, `MaximumPedestrians`, `MaximumVehicles`), RIG-DRIVE (F2), RIG-PCFIX (F5), RIG-SAVEPROF and RIG-SAVETYPES (F7), RIG-SHOPEDIT (F6a).

### Batch placement

The F4 gate is the performance segment of the next combined native/perf batch. It replaces the separate "matched performance" windows that many slice checks request (for example b0-7, c2b-7, e5b-6, f3-1, f5h R8, f6b-8, f7a-7 and F2 rig check 10), because G4–G9 record per-window union, component and whole-frame data that those checks can read. The coordinator maps each slice check to the G window that serves it in the batch checklist. Order inside the batch:

1. Correctness and input-only checks on fresh fixtures (unchanged batch order from the [6 Nov results](https://github.com/PeterHartwieg/big-ambitions-persistent-city/blob/docs-history-2026-11-10/docs/checks/rig-2026-11-06-results.md#run-order-for-the-next-batch)).
2. G1 → G2 → G3 at the start of the locked segment.
3. G4–G9, G13 and G14 with the reference arms interleaved. G15 is deferred (Decision 2); `fixtures.json` keeps its definition under `deferred_prepare` and `deferred_windows`, so the generated flow has no `fixture.stress` step and no G15 window.
4. G10.
5. G11 over the collected outputs.
6. G12, only when separately requested, after the gameplay segment and never inside it.

A batch that runs before F2d merges produces a labelled baseline. F4f's final verdict needs the batch after F2d (preferably after F2e), on a head that includes F5i if it has merged by then.

### Chunked execution

Peter, 28 November 2026: the locked PC segment runs as independent sessions of about 60 to 70 minutes instead of one 4 to 8 hour lock. The gate does not change: `perf-gate/v2`, every threshold and budget, the crowd (256 walkers, 64 cars, 120 m), `fixtures.json` and the analyzer's judging are as above.

`python tools/perf-gate/make_gate_flow.py --list-chunks` lists the chunks with their estimated real minutes, and `--chunk <id> --out <flow.json> [--md-out <flow.md>]` writes one chunk flow. Without `--chunk` the generator writes the same single batch flow as before. Each PC chunk takes its own lease and starts with G1-lite: identity and hashes, the profile (autosave recorded and off, settings, PC config recorded, dotnet sampler), the presentation tracer, and the hashes of the checkpoints it loads. The declared crowd and clock factor are checked when the flow is generated and read back at every candidate launch, together with physical bodies after the first candidate load. Then the chunk loads its checkpoints, warms up, runs its windows, and ends with the restore steps (`on_stop`, so also on early exit): PresentMon and sampler stop, priority, mod set, PC config, settings and autosave restored, copies removed, lease released. A restore step runs only while the chunk holds the lease and only for a resource the chunk opened or recorded; a denied or lost lease runs none, and the release comes last. Chunks share only the fixtures chunk's checkpoints on disk.

| Chunk | Checks | Est. min |
| --- | --- | ---: |
| `fixtures` (run first) | loads the pinned `FT ft-f4-declared v1` and saves the checkpoints | 41 |
| `G2-G3` | G2, G3 | 27 |
| `G4.<window>.r<n>`, 12 chunks: W-morning r1-r4, W-lunch r1-r2, W-evening r1-r4, W-midnight r1-r2 | G4 (with G5 on evening S-path, G8 at lunch, evening and midnight); one ABAB repetition of S-stationary and S-path | 51 each |
| `G4.W-evening-High.r1-r2` | G4 report-only arm, outside the overall verdict | 64 |
| `G5.W-evening.S-sweep.r1-r2`, `.r3-r4` | G5 | 64 each |
| `G6.W-evening.S-drive.r1-r2`, `.r3-r4` | G6 | 64 each |
| `G7.W-lunch.S-manage.r1-r2` | G7 | 64 |
| `G9` | G9 | 45 |
| `G13` | G13 | 30 |
| `G14` | G14 | 93 |
| `G10` | G10 (warm-up before each L4 skip) | 17 |
| `G11` | box-side rollup, no rig lease | 0 |

**Existing fixture.** Rig produced the gate fixture on 28 November, so the `fixtures` chunk loads it by name instead of producing a city; `FT-F4-Declared.existing` in `fixtures.json` pins the save `FT ft-f4-declared v1` (`ft-f4-declared@1`, sha256 `08fd5d509974c0c0efa9a056e1a9ba05b762fadd494c4d657b730daaf5ceff43`), unsealed, at day 3 06:00 with 1000 residents and three staffed food shops, and wins over `produce` and `prepare`. Right after it acquires the lease the chunk deletes any fixtures record of its run. It hashes the source before launch and stops before any timing on a mismatch, loads a disposable copy and compares its persisted `persistentcity:state_v1` SHA-256 (RIG-PCSTATE, before any time advance or save) with `pc_persisted_state_sha256`, the value Rig 28 Nov e read from that copy. It loads the copy by name and pauses it with a separate `time` call as the next step, the sequence of the Rig cold-load template; nothing is extracted before the load, because RIG-PCSAVE needs a loaded city. The FT clock reply (`result.clock`) must show day 3 06:00, paused. With the copy loaded and paused it extracts the copy file's serialized native day, hour and fractional minute with RIG-PCSAVE; that value must show day 3 hour 6 with its fractional minute inside that FT minute, and the live native clock from `pcstate keys` must equal it exactly. Readiness lets the load-time clock retime commit at most once, counted by its `Food reach at clock rate` line, whose rate is recorded and not compared, with no restart, and waits for that retime's three report lines. After readiness, once StartCityClock has applied the factor, it reads `configuredCalendarFactor` from `AccountingDiagnostics` and requires the declared `GameClockFactor`, because the FT speed readback is divided by the GameSpeed preference and does not give the native rate. It reads the population manifest, then checks that the FT clock still shows the same day, time, pause and speed, that the native clock still equals the copy extraction exactly, and that no later commit or restart line appeared, and saves `FT-F4-Declared@d3-0600`. In the same process it extracts that checkpoint's serialized native day, hour and fractional minute with RIG-PCSAVE, which must equal the copy extraction exactly. It then reloads a disposable copy of that PC-written checkpoint and requires its persisted state to equal `pc_cold_load_state_sha256` (the PC cold-load extraction) before any time advance. It runs the survey on that copy and saves 06:30, 10:00, 11:15, 17:15 and 23:00 in order. Early-stop cleanup deletes the record again and keeps the lease if neither deletion completed. Only after every step passes, including copy removal and the final input verification in cleanup, does it publish, while it still holds the lease, `build/perf-gate/<run>/fixtures-record.json`, written to a temporary file and renamed into place, with the run id, the source hashes, every checkpoint hash and the `logical_population` and `business_load` header values; each later chunk's G1-lite checks that record for its own run and source hashes, imports those two fields, and then hashes the checkpoints it loads. The batch flow never publishes that record: it deletes it after the lease and again in cleanup, and releases the lease only after one deletion completed. Every batch cleanup step runs only while the batch holds the lease, so a denied or lost lease stops no player and restores or removes nothing on a rig another chunk owns; before the acquire the batch only reads. The fresh-city path has no record step, and its flows are byte-identical to before. It skips the producer, the 00:30 aging and `fixture.shops`. The car step is optional while RIG-DRIVE is pending and records "owned car not added", so G6 S-drive and G13 S-session stay not run until a car exists. Every `ft.console` step passes its text as `line`, the argument the Rig `console` call takes.

**W-idle dropped, 29 November 2026.** Peter: "Drop the idle windows from the gate." W-idle needed a checkpoint 30 game minutes before its 03:00 start, and the RLO 1.0.35 gate fixture `FT ft-f4-declared v1`, which Rig produced on 28 November, starts at day 3 06:00, so the fixtures chunk cannot create that checkpoint from it. A separate fixture from the evening before was offered and declined. The window and its two chunks are gone: `fixtures.json` has no W-idle, `--list-chunks` does not list it and ends with a line naming this decision, `--chunk G4.W-idle.r1` fails as an unknown chunk, and the rollup does not require it; a stray `report-G4.W-idle.*.json` is refused as an unknown chunk by both `--rollup` and `--rollup-dir`, so G11 writes no rollup while one is in its directory. The background-floor stress, S-stationary and S-path at 03:00, is no longer measured by this gate, and the gate makes no claim about it. Generating a flow still refuses any load of a checkpoint the fixtures chunk does not create.

Estimates are at the declared unheld pace and count loads, warm-up, prime windows, gate windows, segments and checkpoint advances. The generator refuses any chunk other than G14 estimated over 70 minutes. G14 is the exception: its three soak days run in one game process, because splitting them across sessions resets the managed heap and R1 can no longer be judged. The generator refuses any split G14 id. G12 is not requested; G15 stays deferred.

**Rollup.** Each chunk's box-side steps run `analyze.py` on that chunk alone and write `report-<chunk id>.json`; a chunk with segments then adds the rig's segment records (complete, valid) under `segments` without touching the analyzer's rows. G11 runs `python tools/perf-gate/report.py --rollup-dir . --json-out rollup.json --md-out rollup.md`, which reads the reports present; `--rollup <reports>` also works:

- Every chunk header carries the same campaign identity: the host capability inventory (every capability with its version) and the fixtures chunk's provenance record. `pc_config` and `settings_read_back` are the chunk's effective declared values: G9 runs GameClockFactor 1 and the High-preset arm reads back High.
- The rollup is refused when the reports differ in any other Decision 8 header field (`contract-v2.json` `header.required`), contract, contract SHA-256 or source, when a report's `pc_config` or `settings_read_back` differs from its chunk's declared value, or when a report holds windows or segments from another chunk.
- A row fails when any report fails it. A row passes when every chunk that measures it has a complete report that passes it; `dense_street` needs one. A chunk without a report is `not run`. A report is complete when every gate window is present and valid and every segment has a complete, valid record; an incomplete report establishes nothing.
- Reruns: all reports for a chunk are read. One complete passing report establishes the chunk, and a failure in any of them stays a failure.
- Overall: `not established` until every required chunk has a complete report, with failed rows kept at row level; then `fail` when a judged row fails, otherwise the analyzer's overall rule, including the native-baseline exception.
