import copy
import json
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import make_gate_flow as gen  # noqa: E402

FIXTURES, SCRIPTS, CONTRACT, DIGEST = gen.load_inputs()

LOADS = {'process.launch', 'ft.load', 'fixture.stress'}
TIME_JUMPS = LOADS | {'ft.save', 'time_machine.skip', 'fixture.produce'}
PROBE_LABEL = re.compile(r'^[A-Za-z0-9._-]{1,64}$')
PLAN_PENDING = {
    'G1': {'RIG-FOREGROUND', 'RIG-PRIORITY'},
    'G2': {'RIG-PERF-UNION'},
    'G3': {'RIG-PRESENT'},
    'G4': {'RIG-PERF-UNION', 'RIG-PRESENT', 'RIG-FOREGROUND', 'RIG-SHOPFIX'},
    'G5': {'RIG-PCCONFIG', 'RIG-PERF-UNION', 'RIG-PRESENT'},
    'G6': {'RIG-DRIVE', 'RIG-PERF-UNION', 'RIG-PRESENT'},
    'G7': {'RIG-UI-SCRIPT', 'RIG-PERF-UNION', 'RIG-PRESENT'},
    'G8': {'RIG-SHOPFIX', 'RIG-PERF-UNION', 'RIG-PRESENT'},
    'G9': {'RIG-PCCONFIG', 'RIG-PERF-UNION'},
    'G10': {'RIG-PERF-UNION'},
    'G13': {'RIG-UI-SCRIPT', 'RIG-SHOPEDIT', 'RIG-DRIVE', 'RIG-PERF-UNION', 'RIG-PRESENT'},
    'G14': {'RIG-PERF-UNION'},
}
OP_NEEDS = {
    'probe.': 'RIG-PERF-UNION', 'trace.': 'RIG-PRESENT', 'settings.': 'RIG-FOREGROUND', 'priority.': 'RIG-PRIORITY',
    'sampler.': 'RIG-PRIORITY', 'pcconfig.': 'RIG-PCCONFIG', 'fixture.shops': 'RIG-SHOPFIX',
    'drive.': 'RIG-DRIVE', 'ui.': 'RIG-UI-SCRIPT', 'shop.edit_price': 'RIG-SHOPEDIT',
}


def build(fixtures=FIXTURES, scripts=SCRIPTS, contract=CONTRACT, **kw):
    return gen.build_flow(fixtures, scripts, contract, DIGEST, **kw)


FLOW = build()
STEPS = FLOW['steps']
WINDOWS = FLOW['windows']
EXISTING = FIXTURES['fixtures']['FT-F4-Declared']['existing']
FRESH_FIXTURES = copy.deepcopy(FIXTURES)
del FRESH_FIXTURES['fixtures']['FT-F4-Declared']['existing']
FRESH_FLOW = build(FRESH_FIXTURES)
FRESH_STEPS = FRESH_FLOW['steps']


def fresh_index(step):
    return int(step['id']) - 1


def index_of(step):
    return int(step['id']) - 1


def window_steps(wid):
    return [s for s in STEPS if s['window'] == wid]


def first_start(wid):
    return next(s for s in window_steps(wid) if s['op'] in ('trace.start', 'probe.measure_start'))


class AutosaveTests(unittest.TestCase):
    def test_autosave_verified_after_every_load(self):
        loads = [s for s in STEPS if s['op'] in LOADS]
        self.assertGreater(len(loads), 100)
        for s in loads:
            nxt = STEPS[index_of(s) + 1]
            if nxt['op'] == 'ft.time' and nxt['args'].get('pause') is True and s['op'] == 'ft.load':
                nxt = STEPS[index_of(s) + 2]
            self.assertEqual(nxt['op'], 'autosave.verify_off', f"step {s['id']} {s['op']} not followed by an autosave check")
            self.assertEqual(nxt['process'], s['process'])

    def test_autosave_verified_before_every_window(self):
        self.assertTrue(WINDOWS)
        for w in WINDOWS:
            start = first_start(w['id'])
            i = index_of(start) - 1
            while STEPS[i]['op'] != 'autosave.verify_off':
                self.assertNotIn(STEPS[i]['op'], TIME_JUMPS, f"{w['id']}: {STEPS[i]['op']} between check and start")
                i -= 1
            check = STEPS[i]
            self.assertEqual(check['window'], w['id'])
            self.assertEqual(check['process'], start['process'])
            self.assertLessEqual(index_of(start) - i, 6, f"{w['id']}: autosave check is not immediately before the start")

    def test_autosave_recorded_once_first_and_restored_last(self):
        records = [s for s in STEPS if s['op'] == 'autosave.record_disable']
        self.assertEqual(len(records), 1)
        first_launch = next(s for s in STEPS if s['op'] == 'process.launch')
        self.assertLess(index_of(records[0]), index_of(first_launch))
        restore = [s for s in STEPS if s['op'] == 'autosave.restore']
        self.assertEqual(len(restore), 1)
        last_stop = [s for s in STEPS if s['op'] == 'process.stop'][-1]
        self.assertGreater(index_of(restore[0]), index_of(last_stop))
        self.assertEqual(STEPS[index_of(restore[0]) + 1]['op'], 'autosave.verify_restored')

    def test_save_receipts_around_every_window(self):
        for w in WINDOWS:
            steps = window_steps(w['id'])
            reads = [s for s in steps if s['op'] == 'save_epoch.read']
            if w['build'] == 'candidate':
                self.assertEqual(len(reads), 2, w['id'])
                self.assertIn('unchanged', reads[1]['args']['expect'])
            if any(s['op'] == 'probe.measure_start' for s in steps):
                stop = next(index_of(s) for s in steps if s['op'] == 'probe.measure_stop')
                counter = [s for s in steps if s['op'] == 'probe.status' and index_of(s) > stop]
                self.assertTrue(counter and counter[0]['args']['expect']['saves_in_window'] == 0, w['id'])
            else:
                self.assertEqual(w['build'], 'candidate', 'a window without the probe needs the PC epoch')

    def test_reference_save_receipts_need_no_persistent_city_projection(self):
        reference = [w for w in WINDOWS if w['build'] == 'reference']
        self.assertGreater(len(reference), 30)
        for p in FLOW['processes']:
            if p['build'] == 'reference':
                ops = {s['op'] for s in STEPS if s['process'] == p['process']}
                self.assertNotIn('save_epoch.read', ops)
                self.assertNotIn('pc.readiness', ops)


class WindowLengthTests(unittest.TestCase):
    def test_every_window_has_300_clean_seconds_after_warmup_by_construction(self):
        floor = CONTRACT['windows']['min_clean_real_seconds']
        warm = CONTRACT['windows']['warmup_real_seconds']
        fast = FIXTURES['declared_pace']['real_seconds_per_game_minute'] * FIXTURES['fast_pace_fraction']
        gate = [w for w in WINDOWS if w['kind'] == 'window']
        fresh_gate = [w for w in FRESH_FLOW['windows'] if w['kind'] == 'window']
        self.assertEqual(len(fresh_gate), 76)
        self.assertNotIn('blocked', FLOW)
        self.assertEqual(len(gate), len(fresh_gate))
        for w in gate:
            steps = window_steps(w['id'])
            run = next(s for s in steps if s['op'] == 'script.run')
            terms = run['until']['all']
            self.assertTrue(all(len(t) == 1 for t in terms), 'stop terms are all-of, so none can end the window early')
            if w['matched']:
                self.assertEqual([list(t) for t in terms], [['game_minutes_since_start_at_least']], w['id'])
                self.assertGreaterEqual(terms[0]['game_minutes_since_start_at_least'] * fast, floor, w['id'])
                self.assertGreaterEqual(run['until']['short_if_clean_real_seconds_below'], floor, w['id'])
                planned = terms[0]['game_minutes_since_start_at_least'] * fast
            else:
                clean = [t['clean_real_seconds_at_least'] for t in terms if 'clean_real_seconds_at_least' in t]
                self.assertEqual(len(clean), 1, w['id'])
                self.assertGreaterEqual(clean[0], floor, w['id'])
                planned = clean[0]
            self.assertGreater(run['until']['abort_after_real_seconds'], planned)
            start = index_of(first_start(w['id']))
            last_load = max(index_of(s) for s in STEPS[:start] if s['op'] in LOADS)
            between = STEPS[last_load:start]
            ready = [index_of(s) for s in between if s['op'] in ('pc.readiness', 'native.readiness')]
            warmups = [s for s in between if s['op'] == 'wait.real' and s['args'].get('discard')
                       and s['args']['seconds'] >= warm and ready and index_of(s) > min(ready)]
            self.assertTrue(ready, f"{w['id']}: no readiness after the last load")
            self.assertTrue(warmups, f"{w['id']}: no {warm} s discarded warm-up after readiness")
            want = 'pc.readiness' if w['build'] == 'candidate' else 'native.readiness'
            self.assertTrue(any(s['op'] == want for s in between), w['id'])

    def test_game_span_at_declared_pace_covers_the_clean_floor(self):
        pace = FIXTURES['declared_pace']['real_seconds_per_game_minute']
        for w in WINDOWS:
            if w['kind'] == 'window' and w['game_span_minutes']:
                self.assertGreaterEqual(w['game_span_minutes'] * pace / w['labels']['native_speed'],
                                        CONTRACT['windows']['min_clean_real_seconds'], w['id'])

    def test_clean_floor_follows_the_contract(self):
        contract = copy.deepcopy(CONTRACT)
        contract['windows']['min_clean_real_seconds'] = 600
        flow = build(contract=contract)
        fast = FIXTURES['declared_pace']['real_seconds_per_game_minute'] * FIXTURES['fast_pace_fraction']
        for s in flow['steps']:
            if s['op'] == 'script.run' and s['window'] and not s['window'].startswith(('p', 'G')):
                until = s['until']
                if 'short_if_clean_real_seconds_below' in until:
                    self.assertEqual(until['short_if_clean_real_seconds_below'], 600)
                    self.assertGreaterEqual(until['all'][0]['game_minutes_since_start_at_least'] * fast, 600)
                else:
                    floor = next(t['clean_real_seconds_at_least'] for t in until['all'] if 'clean_real_seconds_at_least' in t)
                    self.assertGreaterEqual(floor, 600, s['window'])

    def test_matched_pairs_stop_at_the_same_game_span(self):
        spans = {}
        for w in WINDOWS:
            if w['kind'] == 'window' and w['matched']:
                key = (w['labels']['condition'], w['script'], w['labels']['arm'], w['labels']['repetition'])
                run = next(s for s in window_steps(w['id']) if s['op'] == 'script.run')
                spans.setdefault(key, {})[w['build']] = run['until']['all'][0]['game_minutes_since_start_at_least']
        self.assertGreater(len(spans), 30)
        for key, by_build in spans.items():
            self.assertEqual(set(by_build), {'reference', 'candidate'}, key)
            self.assertEqual(by_build['reference'], by_build['candidate'], key)

    def test_window_speed_is_set_before_warmup_and_gate(self):
        for w in WINDOWS:
            if w['kind'] == 'segment':
                continue
            steps = window_steps(w['id'])
            start = index_of(first_start(w['id']))
            last_load = max(index_of(s) for s in STEPS[:start] if s['op'] in LOADS)
            warmup = next(index_of(s) for s in steps if s['op'] == 'wait.real' and s['args'].get('discard'))
            speeds = [s for s in STEPS[last_load:warmup] if s['op'] == 'ft.time' and 'speed' in s['args']]
            self.assertTrue(speeds, w['id'])
            self.assertEqual(speeds[-1]['args']['speed'], w['labels']['native_speed'], w['id'])
            gate = [s for s in steps if s['op'] == 'wait.until_game_minute']
            if gate:
                before = [s for s in STEPS[last_load:index_of(gate[0])] if s['op'] == 'ft.time']
                self.assertEqual(before[-1]['args']['speed'], w['labels']['native_speed'])
            between = [s for s in STEPS[warmup:start] if s['op'] == 'ft.time']
            self.assertFalse(between, f"{w['id']}: speed changes after the warm-up")

    def test_probe_arms_only_after_the_native_load_finished(self):
        arms = [s for s in STEPS if s['op'] == 'probe.arm']
        self.assertGreater(len(arms), 100)
        for a in arms:
            i = index_of(a)
            last_load = max((j for j in range(i) if STEPS[j]['op'] in LOADS and STEPS[j]['process'] == a['process']))
            if STEPS[last_load]['op'] == 'process.launch':
                continue
            done = [j for j in range(last_load, i) if STEPS[j]['op'] == 'native.load_done']
            self.assertTrue(done, f"probe.arm {a['id']} before the native load finished")

    def test_first_window_of_every_process_is_a_discarded_prime(self):
        by_process = {}
        for w in WINDOWS:
            if w['kind'] != 'segment':
                by_process.setdefault(w['process'], []).append(w)
        for p, ws in by_process.items():
            self.assertEqual(ws[0]['kind'], 'prime', f'process {p}')
            self.assertTrue(ws[0]['labels']['first_in_process'])
            self.assertTrue(all(not w['labels']['first_in_process'] for w in ws[1:]))
        for w in WINDOWS:
            if w['kind'] == 'segment' and w['latency']:
                self.assertEqual(w['checks'], ['G10'], 'only latency segments measure a fresh process')
            elif w['kind'] == 'segment':
                self.assertTrue(any(x['kind'] == 'prime' and x['process'] == w['process'] for x in WINDOWS), w['id'])

    def test_window_starts_at_the_window_minute_in_both_builds(self):
        for w in WINDOWS:
            if w['kind'] == 'window' and w['labels']['condition'].startswith('W-'):
                gate = [s for s in window_steps(w['id']) if s['op'] == 'wait.until_game_minute']
                self.assertEqual(len(gate), 1, w['id'])
                self.assertEqual(gate[0]['args']['minute'], w['labels']['checkpoint_minute'])
                self.assertLess(index_of(gate[0]), index_of(first_start(w['id'])))


class OrderTests(unittest.TestCase):
    def conditions(self, windows=WINDOWS):
        groups = {}
        for w in windows:
            if w['kind'] == 'window':
                key = (w['labels']['condition'], w['script'], w['labels']['arm'])
                groups.setdefault(key, []).append(w)
        return groups

    def test_abab_order_per_condition(self):
        for windows, least in ((FRESH_FLOW['windows'], 12), (WINDOWS, 12)):
            both = 0
            for key, ws in self.conditions(windows).items():
                builds = [w['build'] for w in ws]
                if set(builds) != {'reference', 'candidate'}:
                    continue
                both += 1
                reps = len(ws) // 2
                self.assertEqual(builds, ['reference', 'candidate'] * reps, key)
                self.assertEqual([w['labels']['repetition'] for w in ws],
                                 [r for r in range(1, reps + 1) for _ in (0, 1)], key)
                for a, b in zip(ws[::2], ws[1::2]):
                    self.assertNotEqual(a['process'], b['process'], 'a build switch needs its own process')
            self.assertGreaterEqual(both, least)

    def test_repetitions_follow_the_plan(self):
        for (condition, script, arm), ws in self.conditions().items():
            if arm != 'primary' or condition.startswith('G'):
                continue
            per_build = len([w for w in ws if w['build'] == 'candidate'])
            self.assertEqual(per_build, 4 if condition in ('W-morning', 'W-evening') else 2, (condition, script))

    def test_matrix_covers_every_window_and_script(self):
        fresh = set(self.conditions(FRESH_FLOW['windows']))
        keys = set(self.conditions())
        self.assertEqual(list(FIXTURES['windows']), ['W-morning', 'W-lunch', 'W-evening', 'W-midnight'])
        self.assertNotIn('blocked', FLOW)
        self.assertNotIn('blocked', FRESH_FLOW)
        for name, w in FIXTURES['windows'].items():
            for script in w['scripts']:
                self.assertIn((name, script, 'primary'), fresh)
                self.assertIn((name, script, 'primary'), keys)
        self.assertFalse([k for k in fresh | keys if 'idle' in k[0]])
        self.assertIn(('W-evening@High', 'S-path', 'report-only'), keys)
        self.assertFalse([k for k in keys if 'caps' in k[0]], 'the declared crowd is the primary arm, not an extra caps arm')
        self.assertEqual({k[2] for k in keys if not k[0].startswith('G')}, {'primary', 'report-only'})
        self.assertEqual({k[0] for k in keys if k[2] == 'report-only'}, {'W-evening@High'})
        self.assertIn(('W-morning', 'S-path', 'primary'), keys)

    def test_deferred_stress_arm_is_not_scheduled(self):
        spec = FIXTURES['fixtures']['FT-F4-Stress10k']
        self.assertEqual(spec['status'], 'deferred')
        self.assertEqual(spec['deferred_windows'], ['W-morning', 'W-evening', 'W-midnight'])
        self.assertIn('fixture.stress', [s['op'] for s in spec['deferred_prepare']])
        self.assertFalse([s for s in STEPS if s['op'] == 'fixture.stress'])
        self.assertFalse([s for s in STEPS if 'G15' in s['checks']])
        self.assertFalse([w for w in WINDOWS if 'G15' in w['checks'] or w.get('labels', {}).get('arm') == 'stress'])
        self.assertTrue([w for w in WINDOWS if 'G4' in w['checks'] and w['kind'] == 'window'])

    def test_labels_never_collide_for_the_analyzer(self):
        seen = set()
        for w in WINDOWS:
            if w['kind'] != 'window':
                continue
            lab = w['labels']
            key = (w['export_group'], lab['build'], lab['condition'], lab['script'], lab['arm'], lab['repetition'])
            self.assertNotIn(key, seen)
            seen.add(key)
            self.assertIn(lab['arm'], CONTRACT['windows']['arms'])
            self.assertEqual(lab['source'], 'native')

    def test_batch_order_follows_the_plan(self):
        first = {}
        for s in STEPS:
            for c in s['checks']:
                first.setdefault(c, index_of(s))
        order = ['G1', 'G2', 'G3', 'G4', 'G9', 'G13', 'G14', 'G10', 'G11', 'cleanup']
        self.assertEqual(sorted(order, key=first.get), order)
        header = next(s for s in STEPS if s['op'] == 'header.require')
        self.assertLess(index_of(header), min(index_of(s) for s in STEPS if s['op'] in ('trace.start', 'probe.measure_start')))


class SaveTests(unittest.TestCase):
    def test_reference_arm_never_saves(self):
        reference = {p['process'] for p in FLOW['processes'] if p['build'] == 'reference'}
        self.assertGreater(len(reference), 15)
        for s in STEPS:
            if s['process'] in reference or s['build'] == 'reference':
                self.assertNotIn(s['op'], ('ft.save', 'autosave.restore'), s['id'])
            if s['op'] == 'fixture.copy' and s['build'] == 'reference':
                self.assertTrue(s['args']['never_save'])
        for p in FLOW['processes']:
            if p['build'] == 'reference':
                mods = next(s for s in STEPS if s['process'] == p['process'] and s['op'] == 'modset.apply')
                self.assertIn('without PersistentCity', mods['args']['set'])
                arm = [s for s in STEPS if s['process'] == p['process'] and s['op'] == 'probe.arm']
                self.assertTrue(arm and all(a['args']['mode'] == 'reference' and 0.1 <= a['args']['factor'] <= 1 for a in arm))

    def test_saves_only_in_fixture_preparation_and_never_inside_a_window(self):
        saves = [s for s in STEPS if s['op'] == 'ft.save']
        self.assertTrue(saves)
        for s in saves:
            self.assertEqual(s['checks'], ['fixtures'])
            self.assertIsNone(s['window'])
            self.assertEqual(s['build'], 'candidate')
        for w in WINDOWS:
            self.assertFalse([s for s in window_steps(w['id']) if s['op'] in ('ft.save', 'autosave.restore')], w['id'])

    def test_every_window_checkpoint_is_saved_before_it_is_loaded(self):
        for steps in (STEPS, FRESH_STEPS):
            saved = {}
            for i, s in enumerate(steps):
                if s['op'] == 'ft.save':
                    saved[s['args']['save']] = i
                if s['op'] == 'fixture.hash' and s['args'].get('expect_sha256') == EXISTING['sha256']:
                    saved[s['args']['save']] = i
                if s['op'] == 'fixture.copy':
                    self.assertIn(s['args']['source'], saved)
                    self.assertLess(saved[s['args']['source']], i)


class CapabilityTests(unittest.TestCase):
    def test_each_pending_capability_is_named_on_the_step_that_needs_it(self):
        hits = {v: 0 for v in OP_NEEDS.values()}
        for s in STEPS + FRESH_STEPS:
            for prefix, cap in OP_NEEDS.items():
                if s['op'] == prefix or (prefix.endswith('.') and s['op'].startswith(prefix)):
                    self.assertIn(cap, s['capabilities']['pending'], f"step {s['id']} {s['op']}")
                    hits[cap] += 1
            for nested in s.get('loop', []) + s.get('samplers', []):
                for prefix, cap in OP_NEEDS.items():
                    if nested['op'] == prefix or (prefix.endswith('.') and nested['op'].startswith(prefix)):
                        self.assertIn(cap, nested['capabilities']['pending'])
                        self.assertIn(cap, s['capabilities']['pending'], f"script.run {s['id']} hides {cap}")
                        hits[cap] += 1
        self.assertTrue(all(hits.values()), hits)

    def test_pending_names_are_pending_in_the_catalogue(self):
        catalogue = FLOW['capabilities']
        for s in STEPS:
            for name in s['capabilities']['pending']:
                self.assertEqual(catalogue[name]['status'], 'pending')
            for name in s['capabilities']['existing']:
                self.assertEqual(catalogue[name]['status'], 'existing')

    def test_each_check_names_the_plan_pending_capabilities(self):
        for flow, skip in ((FRESH_FLOW, set()), (FLOW, {'RIG-SHOPFIX'})):
            for check, want in PLAN_PENDING.items():
                summary = flow['checks'][check]
                have = set(summary['pending']) | set(summary['pending_via_fixture'])
                self.assertLessEqual(want - skip, have, f'{check} misses {sorted(want - skip - have)}')
        self.assertNotIn('RIG-SHOPFIX', FLOW['pending_capabilities'], 'the existing fixture already has its shops')
        self.assertNotIn('RIG-F4-PRODUCER', FLOW['pending_capabilities'], 'the existing fixture is not produced')

    def test_reference_manage_script_has_no_pc_screens(self):
        runs = [s for s in STEPS if s['op'] == 'script.run' and s['args']['script'] == 'S-manage']
        self.assertTrue(runs)
        for s in runs:
            keys = [n['args'].get('keys') for n in s['loop'] if n['op'] == 'ui.key']
            clicks = [n for n in s['loop'] if n['op'] == 'ui.click']
            if s['build'] == 'reference':
                self.assertNotIn('Ctrl+F8', keys)
                self.assertFalse(clicks)
            else:
                self.assertIn('Ctrl+F8', keys)
                self.assertEqual(len(clicks), 3)

    def test_dense_scripts_sample_bodies(self):
        for s in STEPS:
            if s['op'] == 'script.run' and s['args']['script'] == 'S-path':
                every = {n['op']: n['every_real_seconds'] for n in s['samplers']}
                self.assertEqual(every.get('view.screen_pos'), 10)
                self.assertEqual(every.get('log.physical_diagnostics'), 60)

    def test_pending_index_matches_the_steps(self):
        counts = {}
        for s in STEPS:
            for n in s['capabilities']['pending']:
                counts[n] = counts.get(n, 0) + 1
        self.assertEqual({n: v['steps'] for n, v in FLOW['pending_capabilities'].items()}, counts)

    def test_unknown_op_is_refused(self):
        scripts = copy.deepcopy(SCRIPTS)
        scripts['S-path']['loop'].append(dict(op='camera.teleport_somewhere', args={}))
        with self.assertRaises(gen.FlowError):
            build(scripts=scripts)


class HeaderTests(unittest.TestCase):
    def test_run_header_has_every_decision8_and_i1_field_with_a_filling_step(self):
        header = FLOW['run_header']
        ids = {s['id']: s for s in STEPS}
        fields = CONTRACT['header']['required'] + ['logical_population', 'business_load', 'calendar_pace',
                                                   'observed_body_load']
        for field in fields:
            self.assertIn(field, header)
            if field == 'contract_version':
                self.assertEqual(header[field]['value'], 'perf-gate/v2')
                continue
            if field == 'calendar_pace':
                self.assertIn(header[field]['measured_by'], ids)
                continue
            self.assertIn(header[field]['filled_by'], ids, field)
        self.assertEqual(ids[header['machine']['filled_by']]['args']['record'], CONTRACT['header']['machine_fields'])
        self.assertEqual(ids[header['logical_population']['filled_by']]['args']['line'], 'pc population manifest')
        self.assertNotIn('command', ids[header['logical_population']['filled_by']]['args'])
        self.assertEqual(header['calendar_pace']['declared']['real_seconds_per_game_minute'], 3.3)

    def test_every_field_is_available_where_it_is_required(self):
        header = FLOW['run_header']
        require = next(s for s in STEPS if s['op'] == 'header.require')
        self.assertEqual(set(require['args']['fields']),
                         {f for f, spec in header.items() if spec['required_at'] == 'preflight'})
        self.assertEqual({f for f, spec in header.items() if spec['required_at'] == 'export'}, {'observed_body_load'})
        first_assembly = min(index_of(s) for s in STEPS if s['op'] == 'host.assemble_export')
        for field, spec in header.items():
            limit = index_of(require) if spec['required_at'] == 'preflight' else first_assembly
            if spec['filled_by'] is None:
                self.assertNotEqual(spec['value'], '${fill}', f'{field} has neither a value nor a filling step')
            else:
                self.assertLess(int(spec['filled_by']) - 1, limit, f'{field} is filled after it is required')
        first_timed = min(index_of(s) for s in STEPS if s['op'] in ('trace.start', 'probe.measure_start'))
        self.assertLess(index_of(require), first_timed)

    def test_movement_label(self):
        self.assertEqual(build(movement_state='movement=pre-F2d')['run_header']['movement_state']['value'],
                         'movement=pre-F2d')
        rule = next(s for s in STEPS if s['op'] == 'source.identity')['args']['rule']
        self.assertIn('movement=pre-F2d', rule)
        self.assertIn(gen.F2D_COMMIT, rule)


class LifecycleTests(unittest.TestCase):
    def test_producer_runs_stopped_and_unleased_with_its_supported_name(self):
        steps = FRESH_STEPS
        produce = [s for s in steps if s['op'] == 'fixture.produce']
        self.assertTrue(produce)
        lease = next(s for s in steps if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
        first_launch = next(s for s in steps if s['op'] == 'process.launch')
        for s in produce:
            self.assertIsNone(s['process'])
            self.assertLess(fresh_index(s), fresh_index(lease), 'the producer takes its own lease')
            self.assertLess(fresh_index(s), fresh_index(first_launch), 'the producer refuses a running player')
            self.assertEqual(s['requires'], dict(player_running=False, flow_lease_held=False))
            self.assertTrue(s['args']['name'].startswith('FT '), 'the probe arms only in FT cities')
            self.assertIn('${run}', s['args']['name'], 'every batch and retry needs new native save names')
            self.assertEqual(s['args']['ready_save'], s['args']['name'] + ' Ready')
            self.assertIn('${run}', s['args']['evidence'])
            loads = [x for x in steps if x['op'] == 'ft.load' and x['args']['save'] == s['args']['ready_save']]
            self.assertTrue(loads and fresh_index(loads[0]) > fresh_index(lease))
        for flow in (FLOW, FRESH_FLOW):
            releases = [s for s in flow['steps'] if s['op'] == 'rig.lease' and s['args']['action'] == 'release']
            self.assertEqual(int(releases[-1]['id']), len(flow['steps']))

    def test_producer_schema_pin_forces_a_pending_producer(self):
        source = (HERE.parent / 'e5b-native-rig-proof' / 'produce_fixture.py').read_text(encoding='utf-8')
        pin = re.search(r"saved_schema'\)!=(\d+)", source)
        name_rule = re.search(r"startswith\('(FT E5b )'\)", source)
        produce = [s for s in FRESH_STEPS if s['op'] == 'fixture.produce']
        self.assertTrue(produce)
        for s in produce:
            if pin or name_rule:
                self.assertIn('RIG-F4-PRODUCER', s['capabilities']['pending'])
                self.assertNotIn('produce_fixture.py', s['capabilities']['existing'])
            self.assertIn('current writer', s['args']['accepts_schema'])
        self.assertNotIn('produce_fixture.py', FLOW['capabilities'])

    def test_run_ids_give_distinct_producer_saves(self):
        names = {}
        for run in ('b1', 'b2'):
            flow = build(FRESH_FIXTURES, run_id=run)
            produce = next(s for s in flow['steps'] if s['op'] == 'fixture.produce')
            load = next(s for s in flow['steps'] if s['op'] == 'ft.load' and s['args']['save'] == produce['args']['ready_save'])
            self.assertNotIn('${run}', json.dumps(produce['args']) + json.dumps(load['args']))
            names[run] = (produce['args']['name'], produce['args']['ready_save'])
        self.assertTrue(set(names['b1']).isdisjoint(names['b2']))
        with self.assertRaises(gen.FlowError):
            build(run_id='bad/run')

    def test_profile_and_player_changes_happen_under_the_flow_lease(self):
        for steps in (STEPS, FRESH_STEPS):
            lease = next(i for i, s in enumerate(steps) if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
            release = next(i for i, s in enumerate(steps) if s['op'] == 'rig.lease' and s['args']['action'] == 'release')
            changing = ('autosave.', 'settings.', 'pcconfig.', 'sampler.', 'priority.', 'process.', 'modset.',
                        'fixture.copy', 'fixture.shops', 'fixture.stress', 'fixture.car', 'ft.', 'probe.', 'trace.',
                        'rig.restore_files')
            before = [s for s in steps[:lease] if s['op'].startswith(changing)]
            self.assertFalse(before, [s['op'] for s in before])
            self.assertTrue(all(steps[i]['op'] in ('rig.lease',) for i in range(release, len(steps))))
        record = next(fresh_index(s) for s in FRESH_STEPS if s['op'] == 'autosave.record_disable')
        produce = max(fresh_index(s) for s in FRESH_STEPS if s['op'] == 'fixture.produce')
        self.assertGreater(record, produce, 'G1 records the original after the producer restored the profile')
        self.assertFalse([s for s in STEPS if s['op'] == 'fixture.produce'])

    def test_preparation_moves_forward_in_game_time(self):
        for flow in (FLOW, FRESH_FLOW):
            self.check_preparation_moves_forward(flow)

    def check_preparation_moves_forward(self, flow):
        def minute(text):
            day, hm = text.split()[1], text.split()[2]
            return int(day) * 1440 + gen.minute_of(hm)
        STEPS = flow['steps']

        def index_of(step):
            return int(step['id']) - 1
        existing = flow['run_header']['fixtures'].get('existing_source')
        saved = {existing['ft_save']: existing['state_at']} if existing else {}
        prep = [p['process'] for p in flow['processes'] if 'fixtures' in p['checks']]
        self.assertEqual(len(prep), 1)
        for p in prep:
            clock = None
            for s in (x for x in STEPS if x['process'] == p):
                if s['op'] == 'ft.load':
                    name = s['args']['save'].removeprefix('copy of ')
                    clock = minute(saved[name]) if name in saved else None
                elif s['op'] == 'ft.time' and 'advance_to' in s['args']:
                    target = minute(s['args']['advance_to'])
                    if clock is not None:
                        self.assertGreater(target, clock, f"step {s['id']} moves the clock backwards")
                    clock = target
                elif s['op'] == 'ft.save':
                    self.assertEqual(minute(s['args']['at']), clock, s['id'])
                    saved[s['args']['save']] = s['args']['at']
            surveys = [s for s in STEPS if s['process'] == p and s['op'] == 'fixture.anchors']
            self.assertEqual(len(surveys), 1)
            i = index_of(surveys[0])
            load = next(x for x in reversed(STEPS[:i]) if x['op'] == 'ft.load')
            self.assertTrue(load['args']['save'].startswith('copy of '), 'survey runs on a disposable copy')

    def test_every_script_anchor_is_recorded_for_its_fixture(self):
        def anchors_of(fixture):
            spec = FIXTURES['fixtures'][fixture]
            return set((spec.get('survey') or FIXTURES['fixtures'][spec['base']]['survey'])['anchors'])

        def used(step):
            a = step.get('args', {})
            out = [a[k] for k in ('anchor', 'look_at', 'park_at') if k in a]
            return out + list(a.get('waypoints', []))
        checked = 0
        for w in WINDOWS:
            if w['kind'] == 'segment':
                continue
            have = anchors_of(w['fixture'])
            for s in window_steps(w['id']):
                for nested in [s] + s.get('loop', []):
                    for name in used(nested):
                        self.assertIn(name, have, f"{w['id']} uses {name}")
                        checked += 1
        self.assertGreater(checked, 500)
        for name in ('owned-shop-1.door', 'owned-shop-1.inside'):
            self.assertIn(name, anchors_of('FT-F4-Declared'))

    def test_probe_labels_are_accepted_by_f4b(self):
        labels = [s['args']['window'] for s in STEPS if s['op'] == 'probe.measure_start']
        self.assertGreater(len(labels), 100)
        self.assertEqual(len(labels), len(set(labels)))
        for label in labels:
            self.assertRegex(label, PROBE_LABEL)
        for w in WINDOWS:
            if w['kind'] != 'segment':
                self.assertRegex(w['labels']['probe_label'], PROBE_LABEL)
        self.assertTrue(any('@' in w['labels']['condition'] for w in WINDOWS if w['kind'] == 'window'),
                        'conditions keep their report names; only the probe label is mapped')

    def test_every_candidate_applies_the_complete_declared_pc_config(self):
        defaults = FIXTURES['pc_config_defaults']
        record = [s for s in STEPS if s['op'] == 'pcconfig.record']
        self.assertEqual(len(record), 1)
        self.assertEqual(record[0]['checks'], ['G1'])
        for p in FLOW['processes']:
            steps = [s for s in STEPS if s['process'] == p['process']]
            applied = [s for s in steps if s['op'] == 'pcconfig.apply']
            if p['build'] == 'reference':
                self.assertFalse(applied)
                continue
            self.assertEqual(len(applied), 1, p['process'])
            launch = next(s for s in steps if s['op'] == 'process.launch')
            self.assertLess(index_of(applied[0]), index_of(launch))
            rows = applied[0]['args']['rows']
            self.assertEqual(set(rows), set(defaults), 'every declared key, so a leftover profile value is overwritten')
            readback = next(s for s in steps if s['op'] == 'ft.state' and s['args'].get('record') == 'pc_config keys in effect')
            self.assertEqual(readback['args']['expect'], rows)
            want = dict(defaults)
            if p['fixture'] == 'FT-F4-FastestTraveller':
                want['GameClockFactor'] = 1.0
            self.assertEqual(rows, want, p['process'])
        restore = [s for s in STEPS if s['op'] == 'pcconfig.restore']
        self.assertEqual(len(restore), 1)
        self.assertEqual(restore[0]['checks'], ['cleanup'])

    def test_cleanup_runs_on_stop(self):
        cleanup = [s for s in STEPS if s['checks'] == ['cleanup']]
        ops = {s['op'] for s in cleanup}
        for op in ('modset.restore', 'pcconfig.restore', 'settings.restore', 'autosave.restore',
                   'autosave.verify_restored', 'fixture.remove_copies', 'rig.restore_files', 'rig.lease'):
            self.assertIn(op, ops)
        on_stop = [s for s in cleanup if s.get('on_stop')]
        self.assertGreaterEqual(len(on_stop), 11)
        self.assertEqual(STEPS[-len(on_stop):], on_stop, 'the on_stop steps are the tail of the flow')
        self.assertFalse([s for s in STEPS if s.get('on_stop') and s['checks'] != ['cleanup']])
        self.assertIn('on_stop', FLOW['rules']['on_stop'])

    def test_scripts_drive_only_inside_the_car(self):
        for name, script in SCRIPTS.items():
            sequence = script.get('setup', []) + script.get('loop', []) + script.get('teardown', [])
            seated = False
            for step in sequence:
                if step['op'] == 'drive.enter':
                    seated = True
                elif step['op'] == 'drive.exit':
                    seated = False
                elif step['op'] == 'drive.route':
                    self.assertTrue(seated, f'{name}: drive.route outside the car')
                elif step['op'] == 'ft.teleport':
                    self.assertFalse(seated, f'{name}: teleport while driving')
            if name == 'S-session':
                self.assertFalse(seated, 'S-session leaves the car before the loop repeats')


class CliTests(unittest.TestCase):
    def test_cli_output_is_deterministic(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            outs = []
            for i in (1, 2):
                out = tmp / f'flow{i}.json'
                r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--out', str(out),
                                    '--md-out', str(tmp / f'flow{i}.md')], capture_output=True, text=True)
                self.assertEqual(r.returncode, 0, r.stderr)
                outs.append(out.read_bytes())
            self.assertEqual(outs[0], outs[1])
            self.assertEqual(json.loads(outs[0])['format'], 'perf-gate-flow/v1')
        finally:
            shutil.rmtree(tmp)

    def test_cli_refuses_a_bad_script(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            scripts = tmp / 'scripts'
            shutil.copytree(HERE / 'scripts', scripts)
            bad = json.loads((scripts / 'S-path.json').read_text())
            bad['name'] = 'S-other'
            (scripts / 'S-path.json').write_text(json.dumps(bad))
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--out', str(tmp / 'f.json'),
                                '--scripts', str(scripts)], capture_output=True, text=True)
            self.assertEqual(r.returncode, 2)
            self.assertIn('REFUSED', r.stderr)
            self.assertFalse((tmp / 'f.json').exists())
        finally:
            shutil.rmtree(tmp)



DEFAULT_INPUTS_SHA256 = '4c1d1f23c90abca6c9baab44e7fd67715a9bb1b819a00189155d46bac18a08ca'
DEFAULT_FLOW_SHA256 = 'ead27fa1d4e4d94bacaef1e8eecac2d263218953a30ffad11e40ad3298567ab2'
DEFAULT_MD_SHA256 = '8b2e6b9ae2323b9dd4fdcfe0710f9b0641a3390da937569c7fb4ebbe40af7363'
DEFAULT_CHUNKS_SHA256 = '81f1b03a091af885d330dcc9df03e7c428ccc8fa0a40cce7860e2d0bad56dca9'
DEFAULT_LIST_SHA256 = '4de520fb6d0ecf7385ac2e28d1a40fdbd1fa3d4ad09234f9a7f798b214d9570e'
CURRENT_INPUTS_SHA256 = '8e7935477da6c9ef76b9665639dfbd1f446f28e03070f3aa66663c50dbbc88a8'
CURRENT_FLOW_SHA256 = '47b429c69374eaba08f86f3109ae3983b22405e82bd929653f8036a2db516b09'
CURRENT_MD_SHA256 = '8103bcbd66b27de61acba9abcccb5a02c3c079de4b312d2dfe4bd3749990055e'
CATALOGUE = gen.chunk_catalogue(FIXTURES, SCRIPTS, CONTRACT, DIGEST)
PC_CHUNKS = [c['id'] for c in CATALOGUE if c['pc_lock']]
CHUNK_FLOWS = {cid: gen.build_chunk_flow(FIXTURES, SCRIPTS, CONTRACT, DIGEST, cid) for cid in PC_CHUNKS}
FRESH_FIXTURES_CHUNK = gen.build_chunk_flow(FRESH_FIXTURES, SCRIPTS, CONTRACT, DIGEST, 'fixtures')
G1_LITE_OPS = {'rig.identity', 'source.identity', 'artifacts.hash', 'host.check_scopes', 'game.build', 'machine.read',
               'rig.lease', 'autosave.record_disable', 'autosave.verify_off', 'settings.apply_readback',
               'pcconfig.record', 'sampler.start', 'trace.check', 'header.require'}
RESTORE_OPS = ['log.collect', 'process.stop', 'trace.stop', 'sampler.stop', 'priority.restore', 'modset.restore',
               'pcconfig.restore', 'settings.restore', 'autosave.restore', 'autosave.verify_restored',
               'fixture.remove_copies', 'fixture.verify_inputs', 'rig.restore_files', 'rig.lease']
FIXTURES_RESTORE_OPS = RESTORE_OPS[:-3] + ['rig.restore_files', 'fixture.record', 'fixture.verify_inputs', 'rig.lease']


def restore_ops(cid):
    return FIXTURES_RESTORE_OPS if cid == 'fixtures' else RESTORE_OPS


def lease_only_ops(cid):
    return ['rig.restore_files', 'fixture.record', 'rig.lease'] if cid == 'fixtures' else ['rig.restore_files', 'rig.lease']


class ChunkTests(unittest.TestCase):
    def test_default_output_is_byte_identical_without_chunk(self):
        import hashlib
        self.assertNotIn('chunk', FLOW)
        self.assertNotIn('box_side', FLOW)
        if DIGEST != CURRENT_INPUTS_SHA256:
            self.skipTest('fixtures, scripts or contract changed since the existing-fixture baseline')
        tmp = Path(tempfile.mkdtemp())
        try:
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--out', str(tmp / 'flow.json'),
                                '--md-out', str(tmp / 'flow.md')], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(hashlib.sha256((tmp / 'flow.json').read_bytes()).hexdigest(), CURRENT_FLOW_SHA256)
            self.assertEqual(hashlib.sha256((tmp / 'flow.md').read_bytes()).hexdigest(), CURRENT_MD_SHA256)
        finally:
            shutil.rmtree(tmp)

    def test_every_pc_chunk_starts_with_g1_lite_and_ends_with_restore(self):
        for cid, flow in CHUNK_FLOWS.items():
            steps = flow['steps']
            self.assertEqual(steps[0]['checks'], ['G1-lite'], cid)
            require = next(i for i, s in enumerate(steps) if s['op'] == 'header.require')
            first_launch = next(i for i, s in enumerate(steps) if s['op'] in ('modset.apply', 'process.launch'))
            prologue = steps[:min(require, first_launch)]
            self.assertTrue(all(s['checks'] in (['G1-lite'], ['fixtures']) for s in prologue), cid)
            source_hash = {s['op'] for s in prologue if s['checks'] == ['fixtures'] and s['op'] == 'fixture.hash'
                           and s['args'].get('expect_sha256') == EXISTING['sha256'] and cid == 'fixtures'}
            invalidate = {s['op'] for s in prologue if s['op'] == 'fixture.record' and cid == 'fixtures'
                          and s['args']['action'] == 'invalidate'}
            self.assertEqual({s['op'] for s in prologue if s['checks'] == ['fixtures']} - {'fixture.produce', 'rig.lease'}
                             - source_hash - invalidate, set(), cid)
            self.assertLessEqual(G1_LITE_OPS - {'header.require'} - {s['op'] for s in prologue}, set(), cid)
            first_timed = min(i for i, s in enumerate(steps) if s['op'] in ('trace.start', 'probe.measure_start')) \
                if any(s['op'] in ('trace.start', 'probe.measure_start') for s in steps) else len(steps)
            self.assertLess(require, first_timed, cid)
            for save in flow['chunk']['checkpoints']:
                verify = [i for i, s in enumerate(steps) if s['op'] == 'fixture.hash' and s['args']['save'] == save]
                self.assertTrue(verify and verify[0] < first_launch, (cid, save))
            on_stop = [s for s in steps if s.get('on_stop')]
            tail = [s for s in steps[index_of(on_stop[0]):] if not s.get('on_stop')]
            self.assertEqual([(s['op'], s['args']['action']) for s in tail],
                             [('fixture.record', 'publish')] if cid == 'fixtures' else [], cid)
            self.assertEqual([s for s in steps[index_of(on_stop[0]):] if s not in tail], on_stop, cid)
            self.assertEqual([s['op'] for s in on_stop], restore_ops(cid), cid)
            self.assertTrue(all(s['checks'] == ['restore'] for s in on_stop), cid)
            self.assertEqual(steps[-1]['args'], dict(action='release'))
            acquire = [i for i, s in enumerate(steps) if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire']
            self.assertEqual(len(acquire), 1, cid)
            changing = ('autosave.', 'settings.', 'pcconfig.', 'sampler.', 'priority.', 'process.', 'modset.',
                        'fixture.copy', 'ft.', 'probe.', 'trace.')
            self.assertFalse([s for s in steps[:acquire[0]] if s['op'].startswith(changing)], cid)
            launched = [p for p in flow['processes'] if p['build'] == 'candidate']
            bodies = [s for s in steps if s['op'] == 'log.physical_diagnostics' and s['checks'] == ['G1-lite']]
            if cid != 'fixtures':
                self.assertEqual(len(bodies), 1 if launched else 0, cid)
                self.assertEqual(bodies[0]['args']['expect']['MaximumPedestrians'], 256)
                self.assertEqual(bodies[0]['args']['expect']['MaximumVehicles'], 64)
                self.assertEqual(bodies[0]['args']['expect']['PhysicalRadiusMetres'], 120)
            override = FIXTURES['fixtures']['FT-F4-FastestTraveller']['pc_config'] if cid == 'G9' else {}
            self.assertEqual(flow['run_header']['pc_config']['value'], dict(FIXTURES['pc_config_defaults'], **override))
            self.assertEqual([s['op'] for s in on_stop if not s['on_stop_requires']['started_any']],
                             lease_only_ops(cid), cid)

    def test_cleanup_runs_only_while_the_chunk_holds_the_lease(self):
        for cid, flow in CHUNK_FLOWS.items():
            steps = flow['steps']
            ids = [s['id'] for s in steps]
            acquire = next(i for i, s in enumerate(steps) if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
            self.assertEqual(gen.on_stop_plan(flow, ids[:acquire]), [], cid)
            self.assertEqual(gen.on_stop_plan(flow, ids[:acquire + 3], lease_owned=False), [], cid)
            middle = [s['id'] for s in steps if not s.get('on_stop')]
            self.assertEqual(gen.on_stop_plan(flow, middle, lease_owned=False), [], cid)
            opened = {s['op'] for s in steps if not s.get('on_stop')}
            self.assertEqual(gen.on_stop_plan(flow, middle),
                             [s['id'] for s in steps if s.get('on_stop') and (
                                 not s['on_stop_requires']['started_any']
                                 or opened & set(s['on_stop_requires']['started_any']))], cid)
            if 'trace.start' not in opened:
                self.assertNotIn('trace.stop', [steps[ids.index(i)]['op'] for i in gen.on_stop_plan(flow, middle)])
            plan = gen.on_stop_plan(flow, ids[:acquire + 1])
            self.assertEqual([steps[ids.index(i)]['op'] for i in plan], lease_only_ops(cid), cid)
            record = next(i for i, s in enumerate(steps) if s['op'] == 'autosave.record_disable')
            plan = [steps[ids.index(i)]['op'] for i in gen.on_stop_plan(flow, ids[:record + 1])]
            self.assertEqual(plan, ['autosave.restore', 'autosave.verify_restored'] + lease_only_ops(cid), cid)
            self.assertEqual(plan[-1], 'rig.lease')
            self.assertIn('lease', flow['rules']['on_stop'])
            for op, restore in (('process.launch', 'process.stop'), ('trace.start', 'trace.stop'),
                                ('settings.apply_readback', 'settings.restore')):
                hit = next((i for i, s in enumerate(steps) if s['op'] == op and i > acquire and not s.get('on_stop')
                            and not any(t['op'] == op for t in steps[:i])), None)
                if hit is None:
                    continue
                restore_id = next(s['id'] for s in steps if s.get('on_stop') and s['op'] == restore)
                before = [s['id'] for s in steps[:hit] if not s.get('on_stop')]
                if not any(steps[ids.index(i)]['op'] == op for i in before):
                    self.assertNotIn(restore_id, gen.on_stop_plan(flow, before), (cid, op))
                plan = gen.on_stop_plan(flow, before, started=[steps[hit]['id']])
                self.assertIn(restore_id, plan, (cid, op))
                self.assertEqual(steps[ids.index(plan[-1])]['op'], 'rig.lease', (cid, op))
            self.assertEqual(gen.on_stop_plan(flow, ids[:acquire], started=ids[acquire:acquire + 5]), [], cid)
            self.assertEqual(gen.on_stop_plan(flow, ids[:acquire + 1], lease_owned=False,
                                              started=ids[acquire + 1:acquire + 30]), [], cid)
        fixtures = FRESH_FIXTURES_CHUNK['steps']
        produce = [s['id'] for s in fixtures if s['op'] == 'fixture.produce']
        self.assertEqual(gen.on_stop_plan(FRESH_FIXTURES_CHUNK, [s['id'] for s in fixtures[:fixtures.index(
            next(s for s in fixtures if s['op'] == 'fixture.produce'))]] + produce), [])

    def test_snapshot_restores_need_a_completed_snapshot_taken_before_the_change(self):
        pairs = (('autosave.snapshot', 'autosave.record_disable', ('autosave.restore', 'autosave.verify_restored')),
                 ('settings.snapshot', 'settings.apply_readback', ('settings.restore',)),
                 ('modset.snapshot', 'modset.apply', ('modset.restore',)),
                 ('pcconfig.record', 'pcconfig.apply', ('pcconfig.restore',)))
        for cid, flow in CHUNK_FLOWS.items():
            steps = flow['steps']
            ids = [s['id'] for s in steps]
            body = [s for s in steps if not s.get('on_stop')]
            for snap_op, change_op, restores in pairs:
                change = next((i for i, s in enumerate(steps) if s['op'] == change_op and not s.get('on_stop')), None)
                if change is None:
                    continue
                snap = next(i for i, s in enumerate(steps) if s['op'] == snap_op)
                self.assertLess(snap, change, (cid, snap_op))
                restore_ids = [s['id'] for s in steps if s.get('on_stop') and s['op'] in restores]
                self.assertEqual([steps[ids.index(i)]['on_stop_requires']['snapshot'] for i in restore_ids],
                                 [snap_op] * len(restores), (cid, snap_op))
                for plan in (gen.on_stop_plan(flow, ids[:snap], started=[ids[snap]]),
                             gen.on_stop_plan(flow, [s['id'] for s in body if s['op'] != snap_op],
                                              started=[ids[change]])):
                    self.assertFalse(set(restore_ids) & set(plan), (cid, snap_op))
                    self.assertEqual(steps[ids.index(plan[-1])]['op'], 'rig.lease', (cid, snap_op))
                    self.assertIn('rig.restore_files', [steps[ids.index(i)]['op'] for i in plan], (cid, snap_op))
                plan = gen.on_stop_plan(flow, ids[:change], started=[ids[change]])
                self.assertLessEqual(set(restore_ids), set(plan), (cid, snap_op))
                self.assertEqual(steps[ids.index(plan[-1])]['op'], 'rig.lease', (cid, snap_op))
            self.assertIn('snapshot', flow['rules']['on_stop'], cid)

    def test_g10_warms_up_before_each_l4_skip(self):
        steps = CHUNK_FLOWS['G10']['steps']
        skips = [w['id'] for w in CHUNK_FLOWS['G10']['windows'] if w['id'].startswith('G10.skip-120')]
        self.assertEqual(len(skips), 2)
        for wid in skips:
            first = next(i for i, s in enumerate(steps) if s['window'] == wid)
            before = steps[first - 2:first]
            self.assertEqual([s['op'] for s in before], ['ft.time', 'wait.real'], wid)
            self.assertEqual(before[1]['args']['seconds'], CONTRACT['windows']['warmup_real_seconds'])
        default = [s for s in STEPS if 'G10' in s['checks'] and s['op'] == 'wait.real']
        self.assertEqual(default, [])

    def test_every_chunk_fills_its_preflight_fields_before_header_require(self):
        for cid, flow in CHUNK_FLOWS.items():
            steps = flow['steps']
            index = {s['id']: i for i, s in enumerate(steps)}
            require = next(i for i, s in enumerate(steps) if s['op'] == 'header.require')
            for field in steps[require]['args']['fields']:
                spec = flow['run_header'][field]
                if spec['filled_by'] is None:
                    self.assertTrue(spec['value'] != '${fill}' or spec.get('source'), (cid, field))
                else:
                    self.assertLess(index[spec['filled_by']], require, (cid, field))
            readback = steps[index[flow['run_header']['settings_read_back']['filled_by']]]
            self.assertEqual(readback['op'], 'settings.apply_readback', cid)
            declared = flow['chunk']['settings_read_back']
            self.assertEqual({k: readback['args'][k] for k in declared}, declared, cid)
            self.assertTrue(flow['run_header']['settings_read_back']['verified_by'] or not flow['processes'], cid)
            for sid in flow['run_header']['settings_read_back']['verified_by']:
                self.assertTrue(steps[index[sid]]['args']['focused'], cid)
        high = CHUNK_FLOWS['G4.W-evening-High.r1-r2']
        self.assertEqual(high['steps'][int(high['run_header']['settings_read_back']['filled_by']) - 1]['args']['preset'],
                         'High')

    def test_chunk_headers_share_one_campaign_identity(self):
        def campaign(flow):
            h = flow['run_header']
            return (h['rig_capabilities']['used'], h['fixtures'].get('source'), h['fixtures']['names'])
        values = {cid: campaign(f) for cid, f in CHUNK_FLOWS.items() if cid != 'fixtures'}
        self.assertEqual(len({json.dumps(v) for v in values.values()}), 1, values)
        self.assertEqual(values['G9'][0], sorted(gen.CAPABILITIES))
        for cid, flow in CHUNK_FLOWS.items():
            h = flow['run_header']
            self.assertLessEqual(set(h['rig_capabilities']['chunk_uses']), set(h['rig_capabilities']['used']), cid)
            self.assertEqual(h['settings_read_back']['declared'], flow['chunk']['settings_read_back'], cid)
            self.assertEqual(h['pc_config']['value'], flow['chunk']['pc_config'], cid)
        self.assertEqual(CHUNK_FLOWS['G4.W-evening-High.r1-r2']['run_header']['settings_read_back']['declared'],
                         FIXTURES['declared_settings']['report_only_high'])

    def test_chunk_invariants_match_the_full_flow(self):
        prime_ids = set()
        for cid, flow in CHUNK_FLOWS.items():
            steps = flow['steps']
            for i, s in enumerate(steps):
                if s['op'] in LOADS:
                    paused = s['op'] == 'ft.load' and steps[i + 1]['op'] == 'ft.time' and steps[i + 1]['args'].get('pause') is True
                    self.assertEqual(steps[i + 1 + paused]['op'], 'autosave.verify_off', (cid, s['id']))
            seen = set()
            for w in flow['windows']:
                if w['process'] not in seen and w['kind'] != 'segment':
                    self.assertTrue(w['prime'], (cid, w['id']))
                    seen.add(w['process'])
                if w['prime']:
                    self.assertTrue(w['id'].startswith(cid + '.'), w['id'])
                    self.assertNotIn(w['id'], prime_ids)
                    prime_ids.add(w['id'])
                self.assertRegex(w['id'].replace('@', '_'), PROBE_LABEL)
                start = next((s for s in steps if s['window'] == w['id'] and s['op'] in gen.START_OPS), None)
                if start is None:
                    continue
                j = int(start['id']) - 2
                while steps[j]['op'] != 'autosave.verify_off':
                    self.assertNotIn(steps[j]['op'], TIME_JUMPS, (cid, w['id']))
                    j -= 1
            if cid != 'fixtures':
                self.assertFalse([s for s in steps if s['op'] in gen.SAVE_OPS], cid)
            self.assertEqual(flow['contract_version'], 'perf-gate/v2')
            self.assertEqual(flow['inputs_sha256'], DIGEST)

    def test_chunks_cover_exactly_the_default_windows_and_segments(self):
        default = sorted(w['id'] for w in WINDOWS if not w['prime'])
        chunked = sorted(w['id'] for flow in CHUNK_FLOWS.values() for w in flow['windows'] if not w['prime'])
        self.assertEqual(chunked, default)
        by_id = {w['id']: w for w in WINDOWS}
        for flow in CHUNK_FLOWS.values():
            for w in flow['windows']:
                if not w['prime']:
                    self.assertEqual({k: v for k, v in w.items() if k != 'process'},
                                     {k: v for k, v in by_id[w['id']].items() if k != 'process'}, w['id'])

    def test_no_chunk_except_g14_is_estimated_over_70_minutes(self):
        for c in CATALOGUE:
            if c['id'] == 'G14':
                self.assertGreater(c['estimated_minutes'], gen.CHUNK_MAX_MINUTES)
                self.assertIn('longer than', gen.list_chunks([c]))
                continue
            self.assertLessEqual(c['estimated_minutes'], gen.CHUNK_MAX_MINUTES, c['id'])
            self.assertIsNone(c['long'])
        for cid, flow in CHUNK_FLOWS.items():
            self.assertEqual(flow['chunk']['estimated_minutes'], round(flow['estimated_real_seconds'] / 60, 1))
            self.assertGreater(flow['estimated_real_seconds'], 0, cid)

    def test_a_chunk_over_the_target_is_refused(self):
        slow = copy.deepcopy(FIXTURES)
        slow['prime_window_real_seconds'] = 1500
        with self.assertRaises(gen.FlowError) as ctx:
            gen.build_chunk_flow(slow, SCRIPTS, CONTRACT, DIGEST, 'G4.W-midnight.r1')
        self.assertIn('over the 70 min target', str(ctx.exception))
        listing = gen.list_chunks(gen.chunk_catalogue(slow, SCRIPTS, CONTRACT, DIGEST))
        self.assertIn('REFUSED', listing)
        gen.build_chunk_flow(slow, SCRIPTS, CONTRACT, DIGEST, 'G14')

    def test_g14_is_one_chunk_and_never_split(self):
        flow = CHUNK_FLOWS['G14']
        soak = [w for w in flow['windows'] if w['kind'] == 'window']
        self.assertEqual(len(soak), 3)
        self.assertEqual(len({w['process'] for w in soak}), 1)
        self.assertEqual(len([s for s in flow['steps'] if s['op'] == 'process.launch']), 1)
        self.assertEqual(len([s for s in flow['steps'] if s['op'] == 'probe.heap']), 3)
        self.assertTrue(flow['chunk']['long'])
        self.assertEqual([c for c in PC_CHUNKS if 'G14' in CHUNK_FLOWS[c]['chunk']['checks']], ['G14'])
        for bad in ('G14.day1', 'G14.d2', 'G14-part2'):
            with self.assertRaises(gen.FlowError) as ctx:
                gen.build_chunk_flow(FIXTURES, SCRIPTS, CONTRACT, DIGEST, bad)
            self.assertIn('resets the managed heap', str(ctx.exception))
        split = gen.Flow(FIXTURES, SCRIPTS, CONTRACT)
        split.windows = [dict(kind='window', checks=['G14'], process=p) for p in (1, 2, 2)]
        with self.assertRaises(gen.FlowError):
            gen._g14_one_process(split)

    def test_g4_runs_one_abab_repetition_per_chunk(self):
        g4 = [c for c in PC_CHUNKS if c.startswith('G4.') and 'High' not in c]
        self.assertEqual(len(g4), sum(w['repetitions'] for w in FIXTURES['windows'].values()))
        self.assertEqual(len(g4), 12)
        self.assertFalse([c for c in g4 if 'idle' in c])
        for cid in g4:
            gate = [w for w in CHUNK_FLOWS[cid]['windows'] if w['kind'] == 'window']
            self.assertEqual([(w['build'], w['script']) for w in gate],
                             [('reference', 'S-stationary'), ('reference', 'S-path'),
                              ('candidate', 'S-stationary'), ('candidate', 'S-path')], cid)
            self.assertEqual(len({w['labels']['repetition'] for w in gate}), 1)
            self.assertEqual(len({w['process'] for w in gate}), 2)

    def test_other_checks_get_their_own_chunks(self):
        ids = set(PC_CHUNKS)
        for cid in ('fixtures', 'G2-G3', 'G9', 'G10', 'G13', 'G14', 'G4.W-evening-High.r1-r2',
                    'G5.W-evening.S-sweep.r1-r2', 'G6.W-evening.S-drive.r1-r2', 'G7.W-lunch.S-manage.r1-r2'):
            self.assertIn(cid, ids)
        self.assertEqual(CHUNK_FLOWS['G2-G3']['chunk']['checks'], ['G2', 'G3'])
        self.assertFalse([c for c in ids if c.startswith(('G12', 'G15', 'G11'))])
        g11 = next(c for c in CATALOGUE if c['id'] == 'G11')
        self.assertFalse(g11['pc_lock'])
        flow = gen.build_chunk_flow(FIXTURES, SCRIPTS, CONTRACT, DIGEST, 'G11')
        self.assertEqual([s['op'] for s in flow['steps']], ['host.rollup'])
        self.assertEqual(flow['processes'], [])
        self.assertEqual(CHUNK_FLOWS['G9']['rules']['excluded']['G12'], 'not requested for the chunked gate')
        fixtures = CHUNK_FLOWS['fixtures']
        self.assertIsNone(fixtures['chunk']['report'])
        self.assertFalse([s for s in fixtures['steps'] if s['op'] == 'fixture.produce'])
        self.assertTrue([s for s in FRESH_FIXTURES_CHUNK['steps'] if s['op'] == 'fixture.produce'])
        self.assertFalse([s for c, f in CHUNK_FLOWS.items() if c != 'fixtures' for s in f['steps']
                          if s['op'] in ('fixture.produce', 'fixture.shops', 'ft.save')])
        for cid, flow in CHUNK_FLOWS.items():
            if flow['chunk']['report']:
                analyze_step = next(s for s in flow['box_side'] if s['op'] == 'host.analyze')
                self.assertIn(f"--json-out report-{cid}.json", analyze_step['args']['command'])
                segments = [w['id'] for w in flow['windows'] if w['kind'] == 'segment']
                record = [s for s in flow['box_side'] if s['op'] == 'host.segments']
                self.assertEqual([s['args']['segments'] for s in record], [segments] if segments else [], cid)

    def test_declared_crowd_is_checked_when_the_chunk_is_generated(self):
        low = copy.deepcopy(FIXTURES)
        low['pc_config_defaults']['MaximumVehicles'] = 24
        with self.assertRaises(gen.FlowError) as ctx:
            gen.build_chunk_flow(low, SCRIPTS, CONTRACT, DIGEST, 'G4.W-midnight.r1')
        self.assertIn('declared crowd', str(ctx.exception))

    def test_chunk_cli(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--list-chunks'],
                               capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            for c in CATALOGUE:
                self.assertIn(c['id'], r.stdout)
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--chunk', 'G9', '--out',
                                str(tmp / 'g9.json'), '--md-out', str(tmp / 'g9.md')], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertEqual(json.loads((tmp / 'g9.json').read_text())['chunk']['id'], 'G9')
            self.assertIn('# Perf gate chunk G9', (tmp / 'g9.md').read_text())
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--chunk', 'G99', '--out',
                                str(tmp / 'x.json')], capture_output=True, text=True)
            self.assertEqual(r.returncode, 2)
            self.assertIn('--list-chunks', r.stderr)
            self.assertFalse((tmp / 'x.json').exists())
        finally:
            shutil.rmtree(tmp)


def console_steps(flow):
    for s in flow['steps']:
        for step in [s] + s.get('loop', []) + s.get('samplers', []):
            if step['op'] == 'ft.console':
                yield step


def as_before_line_rename(flow):
    flow = copy.deepcopy(flow)
    for step in console_steps(flow):
        step['args'] = {('command' if k == 'line' else k): v for k, v in step['args'].items()}
    return flow


def dump(flow):
    return json.dumps(flow, indent=1, sort_keys=True) + '\n'


FIXTURES_CHUNK = CHUNK_FLOWS['fixtures']
LATER_CHECKPOINTS = ['FT-F4-Declared@d3-0630', 'FT-F4-Declared@d3-1000', 'FT-F4-Declared@d3-1115',
                     'FT-F4-Declared@d3-1715', 'FT-F4-Declared@d3-2300']


def fixture_steps(flow):
    return [s for s in flow['steps'] if s['checks'] == ['fixtures']]


class ExistingFixtureTests(unittest.TestCase):
    def test_fixtures_json_pins_the_rig_fixture(self):
        self.assertEqual(EXISTING['ft_save'], 'FT ft-f4-declared v1')
        self.assertEqual(EXISTING['rig_fixture'], 'ft-f4-declared@1')
        self.assertEqual(EXISTING['sha256'], '08fd5d509974c0c0efa9a056e1a9ba05b762fadd494c4d657b730daaf5ceff43')
        self.assertEqual(EXISTING['bytes'], 6611790)
        self.assertEqual(EXISTING['pc_cold_load_state_sha256'],
                         'c950efa572dc3b1e2b93ea5b08c192d251f3d787babfed3006a057600968d333')
        self.assertEqual(EXISTING['pc_persisted_state_sha256'],
                         '179fc10348a491686c9d8a9a37f46f2b0e9cf627793d546d7f4fe5e892890039',
                         'the persisted state_v1 RIG-PCSTATE read from the loaded copy in Rig 28 Nov e')
        self.assertEqual((EXISTING['state_at'], EXISTING['sealed'], EXISTING['residents'], EXISTING['shops'],
                          EXISTING['owned_car']), ('day 3 06:00', False, 1000, 3, False))
        self.assertIn('Fixture and population evidence', EXISTING['evidence'])
        self.assertIn('wins', EXISTING['note'])
        self.assertNotIn('/Users/', json.dumps(EXISTING))
        self.assertNotIn('073eab89d66ca8ba7c584130406864473bef7b4ddc46fb61029988a52f8ef13d', json.dumps(FIXTURES))
        spec = FIXTURES['fixtures']['FT-F4-Declared']
        self.assertTrue(spec['produce'] and spec['prepare'], 'the fresh-city path stays documented')

    def test_fresh_path_without_existing_is_byte_identical_to_before(self):
        import hashlib
        tmp = Path(tempfile.mkdtemp())
        try:
            fixtures = tmp / 'fixtures.json'
            fixtures.write_text(json.dumps(FRESH_FIXTURES), encoding='utf-8')
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--out', str(tmp / 'flow.json'),
                                '--md-out', str(tmp / 'flow.md'), '--fixtures', str(fixtures)],
                               capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            flow = json.loads((tmp / 'flow.json').read_text())
            digest = flow['inputs_sha256']
            flow['inputs_sha256'] = DEFAULT_INPUTS_SHA256
            self.assertEqual(hashlib.sha256(dump(as_before_line_rename(flow)).encode()).hexdigest(),
                             DEFAULT_FLOW_SHA256)
            md = (tmp / 'flow.md').read_text().replace(digest[:16], DEFAULT_INPUTS_SHA256[:16])
            self.assertEqual(hashlib.sha256(md.encode()).hexdigest(), DEFAULT_MD_SHA256)
        finally:
            shutil.rmtree(tmp)
        catalogue = gen.chunk_catalogue(FRESH_FIXTURES, SCRIPTS, CONTRACT, DEFAULT_INPUTS_SHA256)
        self.assertEqual(hashlib.sha256(gen.list_chunks(catalogue).encode()).hexdigest(), DEFAULT_LIST_SHA256)
        combined, renamed = hashlib.sha256(), []
        for c in catalogue:
            if not c['pc_lock']:
                continue
            flow = gen.build_chunk_flow(FRESH_FIXTURES, SCRIPTS, CONTRACT, DEFAULT_INPUTS_SHA256, c['id'])
            before = dump(as_before_line_rename(flow))
            if before != dump(flow):
                renamed.append(c['id'])
            combined.update(c['id'].encode() + b'\0' + before.encode() + b'\0' + gen.chunk_markdown(flow).encode()
                            + b'\0')
        self.assertEqual(combined.hexdigest(), DEFAULT_CHUNKS_SHA256)
        self.assertEqual(renamed, ['fixtures', 'G13'], 'only the ft.console line rename differs')

    def test_existing_mode_changes_only_the_fixtures_chunk_body(self):
        for cid, flow in CHUNK_FLOWS.items():
            fresh = gen.build_chunk_flow(FRESH_FIXTURES, SCRIPTS, CONTRACT, DIGEST, cid)
            flow = copy.deepcopy(flow)
            source = flow['run_header']['fixtures'].pop('existing_source')
            self.assertEqual(source['sha256'], EXISTING['sha256'], cid)
            if cid != 'fixtures':
                verify = [s for s in flow['steps'] if s['op'] == 'fixture.record_verify']
                self.assertEqual(len(verify), 1, cid)
                self.assertEqual(verify[0]['args']['sources']['FT-F4-Declared']['sha256'], EXISTING['sha256'], cid)
                self.assertEqual(verify[0]['args']['imports'], ['logical_population', 'business_load'], cid)

                def body(fl):
                    return [{k: v for k, v in s.items() if k != 'id'} for s in fl['steps'] if s['checks'] != ['G1-lite']]

                def lite(fl):
                    return [(s['op'], s['args'].get('save')) for s in fl['steps'] if s['checks'] == ['G1-lite']]
                self.assertEqual(dump(dict(b=body(flow))), dump(dict(b=body(fresh))), cid)
                self.assertEqual([x for x in lite(flow) if x[0] != 'fixture.record_verify'], lite(fresh), cid)
                self.assertEqual(dump(dict(w=[dict(w, steps=None) for w in flow['windows']])),
                                 dump(dict(w=[dict(w, steps=None) for w in fresh['windows']])), cid)
                self.assertEqual(set(flow['capabilities']) - set(fresh['capabilities']), {'RIG-PCSTATE', 'RIG-PCSAVE'}, cid)

    def test_no_producer_and_no_shops_in_the_fixtures_chunk_or_the_full_flow(self):
        for steps in (FIXTURES_CHUNK['steps'], STEPS):
            ops = [s['op'] for s in steps]
            self.assertNotIn('fixture.produce', ops)
            self.assertNotIn('fixture.shops', ops)
            self.assertEqual(len([s for s in steps if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire']), 1)
            self.assertNotIn('RIG-F4-PRODUCER', json.dumps([s['capabilities'] for s in steps]))
            self.assertNotIn('RIG-SHOPFIX', json.dumps([s['capabilities'] for s in steps]))
        self.assertTrue([s for s in FRESH_STEPS if s['op'] == 'fixture.shops'])

    def test_the_pinned_source_is_hashed_before_launch_and_only_copies_are_loaded(self):
        for flow in (FIXTURES_CHUNK, FLOW):
            steps = flow['steps']
            hashes = [i for i, s in enumerate(steps) if s['op'] == 'fixture.hash' and s['args']['save'] == EXISTING['ft_save']]
            self.assertEqual(len(hashes), 1)
            h = steps[hashes[0]]
            self.assertEqual((h['args']['expect_sha256'], h['args']['expect_bytes']), (EXISTING['sha256'], EXISTING['bytes']))
            self.assertIn('stop the chunk before any timing', h['args']['on_mismatch'])
            self.assertIn('on_stop', h['args']['on_mismatch'])
            self.assertIn('never write the source', h['args']['rule'])
            self.assertIsNone(h['process'])
            first_launch = next(i for i, s in enumerate(steps) if s['op'] == 'process.launch' and 'fixtures' in s['checks'])
            first_timed = min(i for i, s in enumerate(steps) if s['op'] in gen.START_OPS) if any(
                s['op'] in gen.START_OPS for s in steps) else len(steps)
            self.assertLess(hashes[0], first_launch)
            self.assertLess(hashes[0], first_timed)
            touching = [s for s in steps if EXISTING['ft_save'] in json.dumps(s['args'])]
            publish = ['fixture.verify_inputs', 'fixture.record'] if flow is FIXTURES_CHUNK else []
            self.assertEqual([s['op'] for s in touching],
                             ['fixture.record', 'fixture.hash', 'fixture.copy', 'ft.load', 'pc.save_extract',
                              'pc.save_extract', 'fixture.record'] + publish)
            self.assertEqual([touching[0]['args']['action'], touching[-1]['args']['action']],
                             ['invalidate', 'publish' if flow is FIXTURES_CHUNK else 'invalidate'])
            self.assertTrue(touching[2]['args']['disposable'])
            self.assertEqual(touching[3]['args']['save'], f"copy of {EXISTING['ft_save']}")
            self.assertFalse([s for s in steps if s['op'] == 'pc.save_extract' and s['args']['save'] == EXISTING['ft_save']],
                             'the pinned source is never extracted, only its loaded copy')
            self.assertEqual(touching[4]['args']['save'], f"copy of {EXISTING['ft_save']}")
            self.assertEqual(touching[4]['args']['after_load_of'], touching[3]['args']['save'])
            self.assertEqual(flow['run_header']['business_load']['filled_by'], h['id'])
            self.assertEqual(h['args']['content']['shops'], 3)

    def test_first_checkpoint_is_the_source_state_and_nothing_earlier_is_made(self):
        steps = FIXTURES_CHUNK['steps']
        saves = [s['args']['save'] for s in steps if s['op'] == 'ft.save']
        self.assertEqual(saves, ['FT-F4-Declared@d3-0600'] + LATER_CHECKPOINTS)
        text = json.dumps(steps)
        for absent in ('@prep', '02:30', '0230', '00:30'):
            self.assertNotIn(absent, text)
        load = next(i for i, s in enumerate(steps) if s['op'] == 'ft.load')
        first_save = next(i for i, s in enumerate(steps) if s['op'] == 'ft.save')
        self.assertEqual(steps[load]['args']['save'], f"copy of {EXISTING['ft_save']}")
        self.assertNotIn('pause', steps[load]['args'])
        pauses = [s for s in steps[load + 1:first_save] if s['op'] == 'ft.time']
        self.assertEqual([s['args']['pause'] for s in pauses], [True])
        self.assertEqual(set(pauses[0]['args']), {'pause', 'rule'})
        self.assertFalse([s for s in steps[load + 1:first_save] if s['op'] in ('ft.load', 'wait.game')])
        self.assertTrue(steps[first_save]['args']['outside_windows'])
        self.assertIsNone(steps[first_save]['window'])
        self.assertEqual(steps[first_save + 1]['op'], 'fixture.hash')
        verify = [s for s in steps[load:first_save] if s['op'] in ('autosave.verify_off', 'pc.readiness', 'ft.console')]
        self.assertEqual([s['op'] for s in verify], ['autosave.verify_off', 'pc.readiness', 'ft.console'])
        self.assertEqual(verify[2]['args']['expect'], dict(residents=1000, visitors_about=2000))
        self.assertEqual(verify[2]['args']['line'], 'pc population manifest')
        anchors = next(i for i, s in enumerate(steps) if s['op'] == 'fixture.anchors')
        tail = [s for s in steps[anchors + 3:] if s['op'] in ('ft.time', 'ft.save', 'fixture.hash')]
        want = []
        for name in LATER_CHECKPOINTS:
            want += [('ft.time', 'day 3 ' + name[-4:-2] + ':' + name[-2:]), ('ft.save', name), ('fixture.hash', name)]
        self.assertEqual([(s['op'], s['args'].get('advance_to') or s['args']['save']) for s in tail], want)

    def test_survey_runs_on_a_disposable_copy_of_the_first_checkpoint(self):
        steps = FIXTURES_CHUNK['steps']
        i = next(i for i, s in enumerate(steps) if s['op'] == 'fixture.anchors')
        self.assertEqual([s['op'] for s in steps[i - 6:i + 3]],
                         ['fixture.copy', 'ft.load', 'autosave.verify_off', 'pc.readiness', 'pc.state', 'ft.time',
                          'fixture.anchors', 'ft.load', 'autosave.verify_off'])
        self.assertEqual(steps[i - 6]['args'], dict(source='FT-F4-Declared@d3-0600', disposable=True, never_save=True))
        self.assertEqual(steps[i - 5]['args']['save'], 'copy of FT-F4-Declared@d3-0600')
        self.assertEqual(steps[i - 1]['args']['advance_to'], FIXTURES['fixtures']['FT-F4-Declared']['survey']['at'])
        self.assertEqual(steps[i + 1]['args']['save'], 'FT-F4-Declared@d3-0600')
        self.assertLess(next(j for j, s in enumerate(steps) if s['op'] == 'ft.save'), i)

    def test_pc_persisted_state_is_compared_before_any_checkpoint(self):
        for steps in (FIXTURES_CHUNK['steps'], STEPS):
            states = [s for s in steps if s['op'] == 'pc.state' and 'expect_sha256' in s['args']]
            self.assertEqual([s['args']['expect_sha256'] for s in states],
                             [EXISTING['pc_persisted_state_sha256'], EXISTING['pc_cold_load_state_sha256']])
            state = states[0]
            self.assertEqual(state['args']['key'], 'persistentcity:state_v1')
            self.assertEqual(state['args']['read'], 'persisted')
            self.assertIn('before any time advance or save', state['args']['boundary'])
            readiness = next(s for s in steps if s['op'] == 'pc.readiness' and s['checks'] == ['fixtures'])
            self.assertLess(index_of(readiness), index_of(state))
            self.assertFalse([s for s in steps[index_of(readiness):index_of(state)] if s['op'] in ('ft.time', 'ft.save')])
            self.assertIn('stop the chunk before any timing', state['args']['on_mismatch'])
            self.assertIn('publish no fixtures record', state['args']['on_mismatch'])
            self.assertEqual(state['capabilities'], dict(existing=['RIG-PCSTATE'], pending=[]))
            load = next(i for i, s in enumerate(steps) if s['op'] == 'ft.load'
                        and s['args']['save'] == f"copy of {EXISTING['ft_save']}")
            first_save = next(i for i, s in enumerate(steps) if s['op'] == 'ft.save')
            self.assertLess(load, index_of(state))
            self.assertLess(index_of(state), first_save)
        self.assertFalse([s for s in FRESH_FIXTURES_CHUNK['steps'] if s['op'] == 'pc.state'])

    def test_fixtures_record_is_published_last_and_bound_to_run_and_source(self):
        for flow in (FIXTURES_CHUNK,):
            steps = flow['steps']
            records = [s for s in steps if s['op'] == 'fixture.record' and s['args']['action'] == 'publish']
            self.assertEqual(len(records), 1)
            rec = records[0]
            self.assertEqual(rec['args']['action'], 'publish')
            self.assertEqual(rec['args']['run'], '${run}')
            self.assertEqual(rec['args']['path'], 'build/perf-gate/${run}/fixtures-record.json')
            self.assertTrue(rec['args']['complete'])
            self.assertEqual(rec['args']['sources']['FT-F4-Declared'],
                             dict(ft_save=EXISTING['ft_save'], sha256=EXISTING['sha256'],
                                  pc_persisted_state_sha256=EXISTING['pc_persisted_state_sha256']))
            self.assertIn('rename it over path', rec['args']['rule'])
            saved = [s['args']['save'] for s in steps if s['op'] == 'ft.save']
            self.assertEqual(rec['args']['checkpoints'], sorted(saved))
            hashed = [s for s in steps if s['op'] == 'fixture.hash' and s['args'].get('record') == 'fixtures[].provenance_hash']
            self.assertEqual(rec['args']['checkpoint_hashes_from'], [s['id'] for s in hashed])
            self.assertEqual(len(rec['args']['source_verified_by']), 3)
            self.assertIn('a stopped chunk publishes no record', rec['args']['rule'])
            self.assertGreater(index_of(rec), max(index_of(s) for s in hashed))
            require = next(s for s in steps if s['op'] == 'header.require')
            self.assertGreater(index_of(rec), index_of(require))
            self.assertFalse([s for s in steps[index_of(rec) + 1:] if not s.get('on_stop') and 'restore' not in s['checks']
                              and 'fixtures' in s['checks']])
        self.assertFalse([cid for cid, f in CHUNK_FLOWS.items() if cid != 'fixtures'
                          and [s for s in f['steps'] if s['op'] == 'fixture.record']])

    def test_the_first_checkpoint_is_saved_at_the_paused_load_boundary(self):
        for flow in (FIXTURES_CHUNK, FLOW):
            steps = flow['steps']
            load = next(s for s in steps if s['op'] == 'ft.load' and s['args']['save'] == f"copy of {EXISTING['ft_save']}")
            self.assertEqual(set(load['args']), {'save', 'rule'}, 'ft.load takes only the save name')
            self.assertNotEqual(steps[index_of(load) - 1]['op'], 'pc.save_extract')
            save = next(s for s in steps if s['op'] == 'ft.save')
            extraction = steps[index_of(save) + 2]
            source = next(s for s in steps if s['op'] == 'pc.save_extract' and s['args']['save'] == load['args']['save'])
            self.assertEqual(source['process'], load['process'])
            self.assertIn('ops_city_required', source['args']['requires'])
            self.assertIn('publish no fixtures record', source['args']['on_mismatch'])
            self.assertIn('day 3 06:00', source['args']['expect'])
            self.assertIn('below the next one', source['args']['expect'])
            self.assertIn('fractional minute included', source['args']['expect'])
            self.assertEqual(source['args']['rule'], gen.SAVE_BOUNDARY_RULE)
            self.assertEqual(steps[index_of(save) + 1]['op'], 'fixture.hash')
            self.assertEqual((extraction['op'], extraction['args']['save']), ('pc.save_extract', save['args']['save']))
            self.assertEqual(extraction['args']['after_load_of'], load['args']['save'])
            self.assertEqual(extraction['process'], load['process'])
            self.assertEqual(extraction['capabilities'][gen.EXISTING], ['RIG-PCSAVE'])
            self.assertIn('ops_city_required', extraction['args']['requires'])
            self.assertIn('publish no fixtures record', extraction['args']['on_mismatch'])
            self.assertIn('fractional minute included', extraction['args']['expect'])
            self.assertEqual(extraction['args']['rule'], gen.SAVE_BOUNDARY_RULE)
            between = steps[index_of(load) + 1:index_of(save)]
            clock, boundary = [s for s in between if s['op'] == 'ft.state']
            natives = [s for s in between if s['op'] == 'pc.state' and s['args'].get('action') == 'keys']
            diagnostics = next(s for s in between if s['op'] == 'pc.state'
                               and s['args'].get('property') == 'AccountingDiagnostics')
            readiness = next(s for s in between if s['op'] == 'pc.readiness')
            self.assertEqual([s['op'] for s in between[:7]],
                             ['ft.time', 'autosave.verify_off', 'ft.state', 'pc.state', 'pc.save_extract',
                              'pc.readiness', 'pc.state'])
            self.assertEqual(between[0]['args']['pause'], True, 'pause is the next step after the load')
            self.assertEqual([between[3], between[4], between[5], between[6]],
                             [natives[0], source, readiness, diagnostics],
                             'the factor is read after readiness, when StartCityClock has applied it')
            self.assertEqual((diagnostics['args']['action'], diagnostics['args']['after']), ('read', readiness['id']))
            self.assertIn('before the save', diagnostics['args']['on_mismatch'])
            self.assertEqual(extraction['args']['consumes'], gen.EXTRACTION_OUTPUT)
            self.assertEqual(len(natives), 2)
            self.assertEqual(steps[index_of(save) - 2:index_of(save)], [boundary, natives[1]])
            self.assertEqual(natives[0]['args']['boundary_of'], clock['id'])
            self.assertEqual(source['args']['boundary_of'], natives[0]['id'])
            self.assertIn(natives[0]['id'], source['args']['expect'])
            self.assertEqual(natives[1]['args']['boundary_of'], source['id'])
            self.assertIn(source['id'], natives[1]['args']['expect'])
            self.assertIn('fractional minute included', natives[1]['args']['expect'])
            self.assertIn(source['id'], extraction['args']['expect'])
            self.assertEqual(extraction['args']['boundary_of'], natives[1]['id'])
            for n in natives:
                self.assertIn('publish no fixtures record', n['args']['on_mismatch'])
            self.assertEqual(clock['args']['expect'], dict(day=3, time='06:00', paused=True))
            launch_rows = next(s for s in steps if s['op'] == 'pcconfig.apply' and s['process'] == load['process'])
            factor = launch_rows['args']['rows']['GameClockFactor']
            self.assertEqual(diagnostics['args']['expect'], dict(configuredCalendarFactor=factor))
            retime = readiness['args']['load_retime']
            self.assertEqual(readiness['args']['clock'], 'paused')
            self.assertEqual((retime['commit_line'], retime['at_most'], retime['restart_line'], retime['restarts'],
                              retime['report_lines']),
                             (gen.RETIME_COMMIT, 1, gen.RETIME_RESTART, 0, list(gen.RETIME_REPORT)))
            self.assertNotIn('rate', retime)
            self.assertIn('AccountingDiagnostics read after readiness', retime['rate_rule'])
            self.assertIn('before the save', readiness['args']['on_mismatch'])
            self.assertEqual(boundary['args']['boundary_of'], clock['id'])
            self.assertEqual(boundary['args']['after_retime_of'], readiness['id'])
            self.assertIn(f"day, time and speed equal to step {clock['id']}", boundary['args']['expect'])
            self.assertIn(gen.RETIME_COMMIT, boundary['args']['expect'])
            self.assertIn(gen.RETIME_RESTART, boundary['args']['expect'])
            self.assertIn('publish no fixtures record', boundary['args']['on_mismatch'])
            self.assertEqual({load['args']['rule'], clock['args']['rule'], boundary['args']['rule'],
                              natives[0]['args']['rule'], natives[1]['args']['rule']}, {gen.SAVE_BOUNDARY_RULE})
            self.assertFalse([s for s in between if s['op'] in ('ft.load', 'wait.game', 'wait.real', 'pcconfig.apply')])
            self.assertFalse([s for s in between if s['op'] == 'ft.time' and s['args'] != between[0]['args']])

    def test_pcsave_runs_only_in_a_process_that_has_loaded_a_city(self):
        flows = dict(CHUNK_FLOWS, batch=FLOW, fresh=dict(steps=FRESH_STEPS),
                     fresh_fixtures=FRESH_FIXTURES_CHUNK)
        extracted = 0
        for cid, flow in flows.items():
            steps = flow['steps']
            for i, s in enumerate(steps):
                if s['op'] != 'pc.save_extract':
                    continue
                extracted += 1
                launch = max(j for j in range(i) if steps[j]['op'] == 'process.launch'
                             and steps[j]['process'] == s['process'])
                loads = [t for t in steps[launch:i] if t['op'] == 'ft.load' and t['process'] == s['process']]
                self.assertTrue(loads, (cid, s['id']))
                saves = [t for t in steps[launch:i] if t['op'] == 'ft.save' and t['process'] == s['process']]
                self.assertIn(s['args']['save'], [t['args']['save'] for t in saves + loads],
                              (cid, 'only a save this process loaded or saved is extracted'))
                self.assertFalse([t for t in steps[launch:i] if t['op'] == 'process.stop'
                                  and t['process'] == s['process']], cid)
                self.assertEqual(s['args']['rule'], gen.SAVE_BOUNDARY_RULE)
            first_load = next((i for i, s in enumerate(steps) if s['op'] == 'ft.load'), len(steps))
            self.assertFalse([s for s in steps[:first_load] if s['op'] == 'pc.save_extract'], cid)
        self.assertEqual(extracted, 4, 'the fixtures chunk and the batch flow each extract the loaded copy and the '
                                       'first checkpoint once')
        self.assertEqual(len([s for s in FIXTURES_CHUNK['steps'] if s['op'] == 'pc.save_extract']), 2)
        self.assertIn('nothing is extracted before the load', gen.SAVE_BOUNDARY_RULE)

    def test_the_save_boundary_reads_the_full_clock_replies_and_one_retime_log(self):
        factor = FIXTURES['declared_pace']['game_clock_factor']
        clock = dict(day=3, weekday='Wednesday', time='06:00', paused=True, speed=1, run_until=None, arrived_at=None,
                     keep_needs=False)
        native = dict(day=3, hour=6, minute=0.01)
        summary = dict(source=dict(name='copy', sha256='x'), native=dict(native, money=1000.0, save_name='copy'),
                       key_count=4)
        extraction = dict(summary, label='checkpoint', evidence_path='pcsave/checkpoint.json', sha256='y', epoch=None)
        take = dict(before=dict(state='idle'), after=dict(id='a1', state='complete', summary=summary))
        diagnostics = dict(property='AccountingDiagnostics', runtime='PersistentCity.Runtime.PopulationRuntime',
                           native=dict(native, save='copy'), value=dict(policy='minute-epoch-drain-v1',
                                                                        configuredCalendarFactor=factor))
        p = '[Mod:PersistentCity] '
        commit = [p + 'Clock retime degraded 2 journeys: each keeps its old pace on its current road edge.',
                  p + 'Food reach at clock rate 0.250 game minutes per second: walking covers 6.0 m per game minute, '
                      'so a 60-minute lunch break with 20 minutes eating and 1 minute service reaches food shops '
                      'within 117 m one way.']
        report = [p + 'Clock retime: body release 0.0 ms over 0 updates, journey retime 3.1 ms over 2 updates '
                      '(snapshot 1, slowest 2.0 ms, restarts 0), final slice and commit 1.2 ms.',
                  p + 'Clock retime allocation: total 1.2 MB.',
                  p + 'Clock retime frames: slowest update 2.0 ms in journeys; routes 1 update.']
        over = [p + 'Clock retime report: frame 812 report 31.0 ms, over 30.0 ms (own update).']
        restart = [p + 'Clock retime inputs changed between slices; the retime restarts in slices (restart 1).']

        def state(change):
            return dict(ok=True, result=dict(clock=dict(clock, **(change or {})), player=dict(money=1000.0)))

        def keys(change):
            return dict(native=dict(native, save='copy', **(change or {})), key_count=4, state_present=True)

        def failures(load=None, load_native=None, factor_read=factor, readiness=commit + report, later=(),
                     boundary=None, boundary_native=None, checkpoint=None, copy=None):
            diag = dict(diagnostics, value=dict(diagnostics['value'], configuredCalendarFactor=factor_read))
            taken = dict(extraction, native=dict(extraction['native'], **(checkpoint or {})))
            pinned = dict(extraction, label='copy', native=dict(extraction['native'], **(copy or {})))
            return gen.save_boundary_failures('day 3 06:00', factor, pinned, taken, state(load), keys(load_native),
                                              diag, list(readiness), list(later), state(boundary),
                                              keys(boundary_native))
        self.assertEqual(failures(), [])
        self.assertEqual(failures(readiness=()), [])
        self.assertEqual(failures(later=over), [], 'the over-bound report of the same retime')
        self.assertEqual(failures(readiness=[x.replace('0.250', '6.667') for x in commit] + report), [],
                         'the rate is recorded, not compared')
        self.assertEqual(failures(readiness=commit, later=report + over),
                         ['readiness ended before the load-time Clock retime wrote its report'])
        self.assertEqual(failures(readiness=commit + report + commit), ['the load-time Clock retime committed more than once'])
        self.assertEqual(failures(readiness=restart + commit + report), ['the load-time Clock retime restarted'])
        self.assertEqual(failures(later=commit), ['a Clock retime committed or restarted after readiness'])
        self.assertEqual(failures(later=restart), ['a Clock retime committed or restarted after readiness'])
        self.assertEqual(failures(load=dict(time='06:01'), boundary=dict(time='06:01')),
                         ['the clock moved between the load and the first read'])
        self.assertEqual(failures(load=dict(paused=False), boundary=dict(paused=False)),
                         ['the clock was not paused at the first read after the load'])
        for change in (dict(time='06:01'), dict(paused=False), dict(speed=3)):
            self.assertEqual(failures(boundary=change), ['the clock was unpaused, moved or changed speed before the save'])
        drifted = dict(minute=0.5)
        self.assertEqual(failures(load_native=drifted, boundary_native=drifted, checkpoint=drifted),
                         ['the native clock moved between the load and the pause',
                          'the native clock moved before the save',
                          'the checkpoint extraction does not equal the copy extraction'],
                         'drift inside 06:00 before the first read: the live reads and the checkpoint agree with '
                         'each other but not with the loaded copy')
        self.assertEqual(failures(load_native=dict(minute=0.02), boundary_native=dict(minute=0.02),
                                  checkpoint=dict(minute=0.02)),
                         ['the native clock moved between the load and the pause',
                          'the native clock moved before the save',
                          'the checkpoint extraction does not equal the copy extraction'])
        same = dict(minute=1.0)
        self.assertEqual(failures(load_native=same, boundary_native=same, checkpoint=same, copy=same),
                         ['the copy extraction is outside the pinned FT minute'])
        for change in (dict(hour=7), dict(day=4), dict(minute=-0.01)):
            self.assertEqual(failures(load_native=change, boundary_native=change, checkpoint=change, copy=change),
                             ['the copy extraction is outside the pinned FT minute'], change)
        self.assertIn('the copy extraction has no native day, hour and minute', failures(copy=dict(minute=None)))
        self.assertEqual(failures(load_native=drifted, boundary_native=drifted, checkpoint=drifted, copy=drifted), [],
                         'the copy may sit anywhere inside the FT minute it was saved at')
        self.assertEqual(failures(boundary_native=drifted, checkpoint=drifted),
                         ['the native clock moved before the save',
                          'the checkpoint extraction does not equal the copy extraction'],
                         'drift inside 06:00 that the FT clock cannot see')
        self.assertEqual(failures(checkpoint=dict(minute=0.02)),
                         ['the checkpoint extraction does not equal the copy extraction'],
                         'the saved checkpoint must carry the loaded clock, fractional minute included')
        self.assertEqual(failures(factor_read=1.0), ['the configured GameClockFactor is not the declared one'])
        self.assertEqual(failures(factor_read=None), ['the configured GameClockFactor is not the declared one'])
        flat = gen.save_boundary_failures('day 3 06:00', factor, extraction, extraction, clock, keys(None),
                                          diagnostics, commit + report, [], clock, keys(None))
        self.assertIn('the clock was not paused at the first read after the load', flat, 'the clock is under result.clock')
        for reply in (extraction, take):
            def run(load_native=None, boundary_native=None):
                return gen.save_boundary_failures('day 3 06:00', factor, reply, reply, state(None), keys(load_native),
                                                  diagnostics, commit + report, [], state(None), keys(boundary_native))
            self.assertEqual(run(), [], 'the fractional minute matches exactly')
            self.assertEqual(run(boundary_native=dict(minute=0.02)), ['the native clock moved before the save'])
            self.assertEqual(run(load_native=dict(minute=0.02), boundary_native=dict(minute=0.02)),
                             ['the native clock moved between the load and the pause',
                              'the native clock moved before the save'])
        for reply in (dict(summary=dict()), dict(take, after=dict(take['after'], summary=dict())),
                      take['after']):
            bare = gen.save_boundary_failures('day 3 06:00', factor, reply, reply, state(None), keys(None),
                                              diagnostics, [], [], state(None), keys(None))
            self.assertIn('the extraction has no native day, hour and minute', bare)
            self.assertIn('the copy extraction has no native day, hour and minute', bare)

    def test_a_stop_after_the_lease_with_invalidation_incomplete_never_releases_a_usable_record(self):
        steps = FIXTURES_CHUNK['steps']
        ids = [s['id'] for s in steps]
        acquire = next(s for s in steps if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
        first, retry = [s for s in steps if s['op'] == 'fixture.record' and s['args']['action'] == 'invalidate']
        publish = next(s for s in steps if s['op'] == 'fixture.record' and s['args']['action'] == 'publish')
        release = steps[-1]
        self.assertEqual(release['on_stop_requires']['completed_any'], [first['id'], retry['id']])
        self.assertTrue(retry['on_stop'])
        self.assertEqual(retry['on_stop_requires']['started_any'], [])
        self.assertEqual({k: retry['args'][k] for k in ('run', 'path', 'sources')},
                         {k: first['args'][k] for k in ('run', 'path', 'sources')})
        self.assertLess(index_of(retry), index_of(publish))
        through_acquire = ids[:index_of(acquire) + 1]
        restore_files = next(s for s in steps if s['op'] == 'rig.restore_files')
        plan = gen.on_stop_plan(FIXTURES_CHUNK, through_acquire, started=[first['id']], failed=[first['id']])
        self.assertEqual(plan, [restore_files['id'], retry['id'], release['id']])
        plan = gen.on_stop_plan(FIXTURES_CHUNK, through_acquire, started=[first['id']], failed=[first['id']],
                                results={retry['id']: False})
        self.assertEqual(plan, [restore_files['id'], retry['id']], 'a failed retry keeps the lease')
        plan = gen.on_stop_plan(FIXTURES_CHUNK, through_acquire + [first['id']], started=[first['id']],
                                results={retry['id']: False})
        self.assertEqual(plan, [restore_files['id'], retry['id'], release['id']], 'the first deletion succeeded')
        for stop in range(index_of(acquire) + 1, index_of(publish)):
            completed = [s['id'] for s in steps[:stop] if not s.get('on_stop')]
            for broke in ([], [first['id']]):
                done = [i for i in completed if i not in broke]
                for retry_ok in (True, False):
                    plan = gen.on_stop_plan(FIXTURES_CHUNK, done, started=[steps[stop]['id']], failed=broke,
                                            results={retry['id']: retry_ok})
                    self.assertNotIn(publish['id'], plan)
                    invalidated = first['id'] in done or (retry['id'] in plan and retry_ok)
                    self.assertEqual(release['id'] in plan, invalidated, (stop, broke, retry_ok))
                    if release['id'] in plan and retry['id'] in plan:
                        self.assertLess(plan.index(retry['id']), plan.index(release['id']))

    def test_a_same_run_retry_that_stops_early_leaves_no_usable_record(self):
        for flow in (FIXTURES_CHUNK, FLOW):
            steps = flow['steps']
            records = [s for s in steps if s['op'] == 'fixture.record' and not s.get('on_stop')]
            if flow is FLOW:
                self.assertEqual([s['args']['action'] for s in records], ['invalidate'])
                records.append(next(s for s in steps if s['op'] == 'fixture.record' and s.get('on_stop')))
            else:
                self.assertEqual([s['args']['action'] for s in records], ['invalidate', 'publish'])
            invalidate, publish = records
            self.assertEqual({k: invalidate['args'][k] for k in ('run', 'path', 'sources')},
                             {k: publish['args'][k] for k in ('run', 'path', 'sources')})
            acquire = next(s for s in steps if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
            self.assertLess(index_of(acquire), index_of(invalidate))
            reads = [i for i, s in enumerate(steps) if s['op'] in ('fixture.hash', 'pc.state', 'ft.save', 'fixture.copy')
                     and s['checks'] == ['fixtures']]
            self.assertLess(index_of(invalidate), min(reads))
            for stop in range(len(steps)):
                record = 'previous complete record'
                for s in steps[:stop]:
                    if s['op'] == 'fixture.record':
                        record = None if s['args']['action'] == 'invalidate' else 'this attempt'
                if stop <= index_of(invalidate):
                    self.assertFalse([i for i in reads if i < stop], stop)
                elif stop <= index_of(publish):
                    self.assertIsNone(record, (flow.get('chunk', {}).get('id'), stop))

    def test_the_pc_cold_load_state_must_match_before_the_record_is_published(self):
        for flow in (FIXTURES_CHUNK, FLOW):
            steps = flow['steps']
            cold = next(s for s in steps if s['op'] == 'pc.state' and s['args'].get('extraction') == 'pc_cold_load')
            self.assertEqual(cold['args']['expect_sha256'], EXISTING['pc_cold_load_state_sha256'])
            self.assertEqual(cold['args']['key'], 'persistentcity:state_v1')
            self.assertEqual(cold['args']['read'], 'persisted')
            self.assertIn('publish no fixtures record', cold['args']['on_mismatch'])
            first_save = next(s for s in steps if s['op'] == 'ft.save')
            self.assertEqual(first_save['args']['save'], 'FT-F4-Declared@d3-0600')
            between = steps[index_of(first_save) + 1:index_of(cold)]
            self.assertEqual([s['op'] for s in between],
                             ['fixture.hash', 'pc.save_extract', 'fixture.copy', 'ft.load', 'autosave.verify_off',
                              'pc.readiness'])
            self.assertEqual(between[1]['args']['save'], 'FT-F4-Declared@d3-0600')
            self.assertEqual(between[2]['args'], dict(source='FT-F4-Declared@d3-0600', disposable=True, never_save=True))
            self.assertEqual(between[3]['args']['save'], 'copy of FT-F4-Declared@d3-0600')
            self.assertEqual(first_save['process'], cold['process'])
            later = [s for s in steps if s['op'] in ('ft.time', 'ft.save') and index_of(s) > index_of(first_save)]
            self.assertLess(index_of(cold), min(index_of(s) for s in later))
            if flow is FIXTURES_CHUNK:
                publish = next(s for s in steps if s['op'] == 'fixture.record' and s['args']['action'] == 'publish')
                self.assertIn(cold['id'], publish['args']['source_verified_by'])
                self.assertLess(index_of(cold), index_of(publish))

    def test_the_lease_is_followed_by_invalidation_before_any_setup(self):
        for flow in (FIXTURES_CHUNK, FLOW):
            steps = flow['steps']
            acquire = next(s for s in steps if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
            after = steps[index_of(acquire) + 1]
            self.assertEqual((after['op'], after['args']['action']), ('fixture.record', 'invalidate'))
            invalidate = after
            setup = [s for s in steps if s['op'] in ('autosave.snapshot', 'settings.snapshot', 'modset.snapshot',
                                                      'autosave.record_disable', 'settings.apply_readback',
                                                      'pcconfig.record', 'sampler.start', 'trace.check')]
            self.assertTrue(setup)
            self.assertLess(index_of(invalidate), min(index_of(s) for s in setup))
            for stop in range(index_of(acquire) + 1, len(steps)):
                record = 'previous complete record'
                for s in steps[:stop]:
                    if s['op'] == 'fixture.record':
                        record = None if s['args']['action'] == 'invalidate' else 'this attempt'
                if index_of(acquire) < stop <= index_of(invalidate):
                    self.assertFalse([s for s in steps[index_of(acquire) + 1:stop] if s['op'] != 'fixture.record'],
                                     stop)
                elif stop > index_of(invalidate) and record != 'this attempt':
                    self.assertIsNone(record, stop)

    def test_the_batch_flow_never_publishes_the_chunk_record_and_keeps_the_lease_until_it_is_deleted(self):
        steps = FLOW['steps']
        ids = [s['id'] for s in steps]
        records = [s for s in steps if s['op'] == 'fixture.record']
        self.assertEqual([(s['args']['action'], bool(s.get('on_stop'))) for s in records],
                         [('invalidate', False), ('invalidate', True)])
        first, retry = records
        self.assertEqual({k: retry['args'][k] for k in ('run', 'path', 'sources')},
                         {k: first['args'][k] for k in ('run', 'path', 'sources')})
        self.assertIn('never publishes a fixtures record', FLOW['rules']['fixtures_record'])
        self.assertIn('completed_any', FLOW['rules']['on_stop'])
        self.assertIn('on_stop_requires.lease', FLOW['rules']['on_stop'])
        self.assertIn('every cleanup step names it', FLOW['rules']['on_stop'])
        release = steps[-1]
        self.assertEqual((release['op'], release['args']), ('rig.lease', dict(action='release')))
        self.assertEqual(release['on_stop_requires']['completed_any'], [first['id'], retry['id']])
        self.assertEqual((retry['on_stop_requires']['lease'], release['on_stop_requires']['lease']),
                         (gen.BATCH_LEASE, gen.BATCH_LEASE))
        removal = next(s for s in steps if s['op'] == 'fixture.remove_copies')
        verify = next(s for s in steps if s['op'] == 'fixture.verify_inputs')
        self.assertTrue(verify.get('on_stop'))
        self.assertLess(index_of(removal), index_of(verify))
        self.assertLess(index_of(verify), index_of(retry))
        acquire = next(s for s in steps if s['op'] == 'rig.lease' and s['args']['action'] == 'acquire')
        through_acquire = ids[:index_of(acquire) + 1]
        for retry_ok in (True, False):
            plan = gen.on_stop_plan(FLOW, through_acquire, started=[first['id']], failed=[first['id']],
                                    results={retry['id']: retry_ok})
            self.assertIn(retry['id'], plan)
            self.assertEqual(release['id'] in plan, retry_ok, 'initial deletion failed')
        completed = [s['id'] for s in steps[:index_of(verify)] if not s.get('on_stop')] + [removal['id']]
        plan = gen.on_stop_plan(FLOW, completed, started=[verify['id']], failed=[verify['id']])
        self.assertEqual(plan[-2:], [retry['id'], release['id']], 'final input check failed')
        cleanup = [s for s in steps if s.get('on_stop')]
        self.assertTrue(all(s['on_stop_requires']['lease'] == gen.BATCH_LEASE for s in cleanup))
        self.assertTrue({'process.stop', 'fixture.remove_copies', 'modset.restore', 'pcconfig.restore',
                         'settings.restore', 'autosave.restore', 'rig.restore_files'} <= {s['op'] for s in cleanup})
        before = [s['op'] for s in steps[:index_of(acquire)]]
        self.assertEqual(set(before), {'rig.identity', 'source.identity', 'artifacts.hash', 'host.check_scopes',
                                       'game.build', 'machine.read'}, 'the batch only reads before the acquire')
        late = [s['id'] for s in steps if not s.get('on_stop')]
        for done, owned in ((ids[:index_of(acquire)], True), (through_acquire, False), (completed, False),
                            (late, False)):
            self.assertEqual(gen.on_stop_plan(FLOW, done, lease_owned=owned, started=[acquire['id']]), [],
                             'denied or lost lease')
        held = gen.on_stop_plan(FLOW, through_acquire, started=[acquire['id']])
        self.assertTrue({'process.stop', 'fixture.remove_copies', 'rig.restore_files'}
                        <= {steps[ids.index(i)]['op'] for i in held}, 'a held lease still restores the rig')
        fresh_cleanup = [s for s in FRESH_FLOW['steps'] if s.get('on_stop')]
        self.assertFalse([s for s in fresh_cleanup if 'on_stop_requires' in s])
        self.assertFalse([s for s in steps if s['op'] == 'fixture.record' and s['args']['action'] == 'publish'])

    def test_the_chunk_publishes_after_copy_removal_and_the_final_input_check_under_its_lease(self):
        steps = FIXTURES_CHUNK['steps']
        ids = [s['id'] for s in steps]
        publish = next(s for s in steps if s['op'] == 'fixture.record' and s['args']['action'] == 'publish')
        self.assertFalse(publish.get('on_stop'))
        self.assertFalse([s for s in steps if s['op'] == 'fixture.verify_inputs' and not s.get('on_stop')])
        verify = steps[index_of(publish) - 1]
        self.assertEqual(verify['op'], 'fixture.verify_inputs')
        self.assertTrue(verify['on_stop'])
        self.assertEqual(verify['on_stop_requires']['started_any'], ['fixture.copy'])
        self.assertEqual(publish['args']['inputs_verified_by'], [verify['id']])
        self.assertEqual(verify['args']['sources'], publish['args']['sources'])
        self.assertIn('publish no fixtures record', verify['args']['on_failure'])
        removal = next(s for s in steps if s['op'] == 'fixture.remove_copies')
        self.assertLess(index_of(removal), index_of(verify))
        self.assertEqual(steps[index_of(publish) + 1], steps[-1])
        self.assertEqual(steps[-1]['args'], dict(action='release'))
        completed = ids[:index_of(verify)]
        plan = gen.on_stop_plan(FIXTURES_CHUNK, completed, started=[verify['id']], failed=[verify['id']])
        self.assertEqual(plan, [steps[-1]['id']], 'a failed post-removal check releases with no record')
        self.assertNotIn(publish['id'], plan)
        self.assertTrue([i for i in completed if steps[ids.index(i)]['op'] == 'fixture.record'
                         and steps[ids.index(i)]['args']['action'] == 'invalidate'])
        early = gen.on_stop_plan(FIXTURES_CHUNK, [s['id'] for s in steps[:index_of(removal)] if not s.get('on_stop')])
        self.assertIn(verify['id'], early, 'early-stop cleanup still verifies inputs')
        self.assertNotIn(publish['id'], early)
        for stop in range(len(steps)):
            if steps[stop] is publish:
                break
            self.assertNotIn(publish['id'], gen.on_stop_plan(FIXTURES_CHUNK, ids[:stop], started=[ids[stop]]))

    def test_the_record_fills_the_header_fields_later_chunks_require(self):
        publish = next(s for s in FIXTURES_CHUNK['steps'] if s['op'] == 'fixture.record'
                       and s['args']['action'] == 'publish')
        by_id = {s['id']: s for s in FIXTURES_CHUNK['steps']}
        fields = publish['args']['header_fields']
        self.assertEqual(by_id[fields['logical_population']['value_from']]['args']['line'], 'pc population manifest')
        self.assertEqual(by_id[fields['business_load']['value_from']]['args']['save'], EXISTING['ft_save'])
        for name, field in fields.items():
            self.assertEqual(FIXTURES_CHUNK['run_header'][name]['filled_by'], field['value_from'], name)
        for cid, flow in CHUNK_FLOWS.items():
            verify = [s for s in flow['steps'] if s['op'] == 'fixture.record_verify']
            if not verify:
                continue
            header = flow['run_header']
            from_record = sorted(k for k, v in header.items() if v.get('filled_by') == verify[0]['id'])
            self.assertTrue(from_record, cid)
            required = next(s for s in flow['steps'] if s['op'] == 'header.require')['args']['fields']
            self.assertEqual(sorted(verify[0]['args']['imports']), from_record, cid)
            self.assertLessEqual(set(from_record), set(fields), cid)
            self.assertLessEqual(set(from_record), set(required), cid)
            for name in from_record:
                self.assertEqual(header[name]['record_field'], f'header_fields.{name}', cid)

    def test_fresh_path_has_no_record_protocol(self):
        for flow in [FRESH_FLOW, FRESH_FIXTURES_CHUNK] + [
                gen.build_chunk_flow(FRESH_FIXTURES, SCRIPTS, CONTRACT, DIGEST, cid) for cid in ('G9', 'G13')]:
            ops = {s['op'] for s in flow['steps']}
            self.assertFalse(ops & {'fixture.record', 'fixture.record_verify', 'pc.state'})
            self.assertNotIn('RIG-PCSTATE', flow['capabilities'])
            self.assertNotIn('RIG-PCSTATE', flow['run_header']['rig_capabilities'].get('used', []))
        self.assertIn('RIG-PCSTATE', FIXTURES_CHUNK['capabilities'])

    def test_later_chunks_verify_the_record_of_this_run_and_source(self):
        def g1(fixtures, run_id):
            flow = gen.build_chunk_flow(fixtures, SCRIPTS, CONTRACT, DIGEST, 'G9', run_id=run_id)
            return [s for s in flow['steps'] if 'G1-lite' in s['checks'] and s['op'].startswith('fixture.')]
        base = g1(FIXTURES, 'run-a')
        verify = base[0]
        self.assertEqual(verify['op'], 'fixture.record_verify')
        self.assertEqual(verify['args']['run'], 'run-a')
        self.assertEqual(verify['args']['path'], 'build/perf-gate/run-a/fixtures-record.json')
        self.assertEqual(verify['args']['checkpoints'], ['FT-F4-Declared@d3-0600'])
        self.assertIn('stop the chunk before timing', verify['args']['on_mismatch'])
        self.assertEqual([s['args']['record'] for s in base[1:]], ['build/perf-gate/run-a/fixtures-record.json'])
        moved = copy.deepcopy(FIXTURES)
        moved['fixtures']['FT-F4-Declared']['existing']['sha256'] = '0' * 64
        self.assertNotEqual(dump(dict(s=g1(FIXTURES, 'run-b'))), dump(dict(s=base)))
        self.assertNotEqual(dump(dict(s=g1(moved, 'run-a'))), dump(dict(s=base)))
        self.assertEqual(g1(moved, 'run-a')[0]['args']['sources']['FT-F4-Declared']['sha256'], '0' * 64)
        first_hash = next(i for i, s in enumerate(CHUNK_FLOWS['G9']['steps']) if s['op'] == 'fixture.hash')
        first_verify = next(i for i, s in enumerate(CHUNK_FLOWS['G9']['steps']) if s['op'] == 'fixture.record_verify')
        self.assertLess(first_verify, first_hash)

    def test_owned_car_step_is_optional_and_recorded(self):
        for steps in (FIXTURES_CHUNK['steps'], STEPS):
            cars = [s for s in steps if s['op'] == 'fixture.car']
            self.assertEqual(len(cars), 1)
            car = cars[0]
            self.assertTrue(car['optional'])
            self.assertIn('never stops the chunk', car['on_missing_capability'])
            self.assertIn('RIG-DRIVE is pending', car['note'])
            self.assertEqual(car['record'], 'owned car not added')
            self.assertEqual(car['for_checks'], ['G6', 'G13'])
            self.assertIn('RIG-DRIVE', car['capabilities']['pending'])
        self.assertEqual(FIXTURES_CHUNK['chunk']['records'], dict(owned_car='owned car not added'))
        for flow in (FIXTURES_CHUNK, FLOW):
            self.assertTrue(flow['pending_capabilities']['RIG-DRIVE'].get('optional_only') is True
                            or flow is FLOW)
        self.assertNotIn('optional_only', FLOW['pending_capabilities']['RIG-DRIVE'])
        self.assertFalse([n for n, v in FIXTURES_CHUNK['pending_capabilities'].items()
                          if v.get('optional_only') and n != 'RIG-DRIVE'])
        self.assertFalse([n for n, v in FRESH_FIXTURES_CHUNK['pending_capabilities'].items() if v.get('optional_only')])
        self.assertFalse([cid for cid, f in CHUNK_FLOWS.items() if cid != 'fixtures' and 'records' in f['chunk']])

    def test_w_idle_is_dropped_from_the_gate(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            for cid in ('G4.W-idle.r1', 'G4.W-idle.r2', 'G4.W-unknown.r1'):
                r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--chunk', cid, '--out',
                                    str(tmp / 'x.json')], capture_output=True, text=True)
                self.assertEqual(r.returncode, 2)
                self.assertEqual(r.stderr, f"REFUSED: unknown chunk {cid!r}; --list-chunks lists the chunk ids\n")
                self.assertFalse((tmp / 'x.json').exists())
            r = subprocess.run([sys.executable, str(HERE / 'make_gate_flow.py'), '--list-chunks'],
                               capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            lines = r.stdout.splitlines()
            rows = [line.split()[0] for line in lines[1:-2]]
            self.assertEqual(rows, [c['id'] for c in CATALOGUE])
            self.assertEqual(len(rows), 25)
            self.assertFalse([line for line in lines[:-1] if 'idle' in line or 'BLOCKED' in line])
            self.assertEqual(lines[-2], '24 PC chunks (22 required reports), 20.8 real hours in total; '
                                        'G12 not requested; G15 deferred')
            self.assertEqual(lines[-1], gen.DROPPED_NOTE)
            self.assertIn("Peter's decision of 2026-11-29", lines[-1])
        finally:
            shutil.rmtree(tmp)
        self.assertFalse([c for c in CATALOGUE if 'blocked' in c])
        self.assertEqual(len(PC_CHUNKS), 24)
        g11 = gen.build_chunk_flow(FIXTURES, SCRIPTS, CONTRACT, DIGEST, 'G11')
        inputs = g11['steps'][0]['args']['inputs']
        self.assertEqual(inputs, [c['report'] for c in CATALOGUE if c['report']])
        self.assertEqual(len(inputs), 23)
        self.assertFalse([x for x in inputs if 'idle' in x])
        flows = dict(CHUNK_FLOWS, G11=g11, full=FLOW, fresh_full=FRESH_FLOW, fresh_fixtures=FRESH_FIXTURES_CHUNK)
        for name, flow in flows.items():
            text = json.dumps(flow) + (gen.markdown(flow) if 'chunk' not in flow else gen.chunk_markdown(flow))
            for absent in ('W-idle', 'd3-0230', '02:30', '03:00', 'Background floor', 'BLOCKED'):
                self.assertNotIn(absent, text, (name, absent))
        created = sorted(s['args']['save'] for s in FIXTURES_CHUNK['steps'] if s['op'] == 'ft.save')
        self.assertEqual(created, [f'FT-F4-Declared@d3-{t}' for t in ('0600', '0630', '1000', '1115', '1715', '2300')])

    def test_loading_a_checkpoint_the_fixtures_chunk_does_not_create_is_refused(self):
        factor = FIXTURES['declared_pace']['game_clock_factor']
        for fixtures in (FIXTURES, FRESH_FIXTURES):
            f = gen.Flow(fixtures, SCRIPTS, CONTRACT)
            f.launch(['G4'], 'candidate', 'FT-F4-Declared')
            with self.assertRaises(gen.FlowError) as ctx:
                f.load(['G4'], 'FT-F4-Declared', gen.minute_of('04:00'), factor)
            self.assertIn('not a checkpoint the fixtures chunk creates', str(ctx.exception))
        f = gen.Flow(FIXTURES, SCRIPTS, CONTRACT)
        f.launch(['G4'], 'candidate', 'FT-F4-Declared')
        with self.assertRaises(gen.FlowError) as ctx:
            f.load(['G4'], 'FT-F4-Declared', gen.minute_of('05:30'), factor)
        self.assertIn('FT-F4-Declared@d3-0530 is not a checkpoint the fixtures chunk creates', str(ctx.exception))
        early = copy.deepcopy(FIXTURES)
        early['windows'] = dict(W_dawn=dict(start='04:00', plan_range='04:00', stresses='synthetic', repetitions=1,
                                            scripts=['S-stationary', 'S-path']), **early['windows'])
        early['fixtures']['FT-F4-Declared']['windows'].insert(0, 'W_dawn')
        fresh_early = copy.deepcopy(early)
        del fresh_early['fixtures']['FT-F4-Declared']['existing']
        with self.assertRaises(gen.FlowError) as ctx:
            gen.build_chunk_flow(early, SCRIPTS, CONTRACT, DIGEST, 'G4.W_dawn.r1')
        self.assertIn('FT-F4-Declared@d3-0330 is not a checkpoint the fixtures chunk creates', str(ctx.exception))
        with self.assertRaises(gen.FlowError):
            gen.build_flow(early, SCRIPTS, CONTRACT, DIGEST)
        with self.assertRaises(gen.FlowError):
            gen.chunk_catalogue(early, SCRIPTS, CONTRACT, DIGEST)
        fixtures_chunk = gen.build_chunk_flow(early, SCRIPTS, CONTRACT, DIGEST, 'fixtures')
        self.assertNotIn('d3-0330', json.dumps(fixtures_chunk))
        fresh = gen.build_chunk_flow(fresh_early, SCRIPTS, CONTRACT, DIGEST, 'G4.W_dawn.r1')
        self.assertEqual(fresh['chunk']['checkpoints'], ['FT-F4-Declared@d3-0330'])
        made = gen.build_chunk_flow(fresh_early, SCRIPTS, CONTRACT, DIGEST, 'fixtures')
        self.assertIn('FT-F4-Declared@d3-0330', [s['args']['save'] for s in made['steps'] if s['op'] == 'ft.save'])

    def test_every_load_in_every_runnable_chunk_is_a_checkpoint_the_fixtures_chunk_creates(self):
        created = {s['args']['save'] for s in FIXTURES_CHUNK['steps'] if s['op'] == 'ft.save'}
        want = {'G2-G3': {'FT-F4-Declared@d3-0630'}, 'G4.W-morning.r1': {'FT-F4-Declared@d3-0630'},
                'G4.W-lunch.r1': {'FT-F4-Declared@d3-1115'}, 'G4.W-evening.r1': {'FT-F4-Declared@d3-1715'},
                'G4.W-midnight.r1': {'FT-F4-Declared@d3-2300'}, 'G9': {'FT-F4-Declared@d3-0600'},
                'G14': {'FT-F4-Declared@d3-0600'}, 'G10': {'FT-F4-Declared@d3-0600'},
                'G13': {'FT-F4-Declared@d3-1000'}, 'G4.W-evening-High.r1-r2': {'FT-F4-Declared@d3-1715'},
                'G5.W-evening.S-sweep.r1-r2': {'FT-F4-Declared@d3-1715'},
                'G6.W-evening.S-drive.r1-r2': {'FT-F4-Declared@d3-1715'},
                'G7.W-lunch.S-manage.r1-r2': {'FT-F4-Declared@d3-1115'}}
        for cid, flow in CHUNK_FLOWS.items():
            if cid == 'fixtures':
                continue
            loaded = {s['args']['source'] for s in flow['steps'] if s['op'] == 'fixture.copy'}
            self.assertTrue(loaded, cid)
            self.assertLessEqual(loaded, created, cid)
            self.assertEqual(sorted(loaded), flow['chunk']['checkpoints'], cid)
            if cid in want:
                self.assertEqual(loaded, want[cid], cid)
            fresh = gen.build_chunk_flow(FRESH_FIXTURES, SCRIPTS, CONTRACT, DIGEST, cid)
            self.assertEqual(fresh['chunk']['checkpoints'], flow['chunk']['checkpoints'], cid)

    def test_every_console_step_takes_line(self):
        flows = dict(CHUNK_FLOWS, full=FLOW, fresh_full=FRESH_FLOW, fresh_fixtures=FRESH_FIXTURES_CHUNK)
        seen = 0
        for name, flow in flows.items():
            for step in console_steps(flow):
                self.assertIn('line', step['args'], name)
                self.assertNotIn('command', step['args'], name)
                seen += 1
        self.assertGreater(seen, 3)
        self.assertTrue(list(console_steps(CHUNK_FLOWS['G13'])), 'S-session console lines are normalised too')
        for spec in FIXTURES['fixtures'].values():
            for s in spec.get('prepare', []) + spec.get('deferred_prepare', []):
                if s['op'] == 'ft.console':
                    self.assertNotIn('command', s['args'])
        with self.assertRaises(gen.FlowError):
            gen.console_args('ft.console', dict(line='a', command='b'))
        self.assertEqual(gen.console_args('host.analyze', dict(command='x')), dict(command='x'))

    def test_fixtures_chunk_estimate_is_under_the_target(self):
        entry = next(c for c in CATALOGUE if c['id'] == 'fixtures')
        self.assertLessEqual(entry['estimated_minutes'], gen.CHUNK_MAX_MINUTES)
        self.assertEqual(entry['estimated_minutes'], FIXTURES_CHUNK['chunk']['estimated_minutes'])
        self.assertEqual(FIXTURES_CHUNK['chunk']['estimated_minutes'],
                         round(FIXTURES_CHUNK['estimated_real_seconds'] / 60, 1))
        pace = FIXTURES['declared_pace']['real_seconds_per_game_minute']
        advances = (gen.minute_of('18:00') - gen.minute_of('06:00')) + (gen.minute_of('23:00') - gen.minute_of('06:00'))
        self.assertGreater(FIXTURES_CHUNK['estimated_real_seconds'], advances * pace / 3)
        self.assertIn(f"{'fixtures':<32} {entry['estimated_minutes']:>7.1f}  PC", gen.list_chunks(CATALOGUE))

    def test_every_chunk_header_carries_the_source_provenance(self):
        for cid, flow in dict(CHUNK_FLOWS, full=FLOW).items():
            source = flow['run_header']['fixtures']['existing_source']
            self.assertEqual({k: source[k] for k in ('ft_save', 'sha256', 'rig_fixture', 'pc_cold_load_state_sha256')},
                             {k: EXISTING[k] for k in ('ft_save', 'sha256', 'rig_fixture', 'pc_cold_load_state_sha256')},
                             cid)
            if cid not in ('fixtures', 'full'):
                hashed = [s for s in flow['steps'] if s['op'] == 'fixture.hash']
                self.assertEqual([s['args']['save'] for s in hashed], flow['chunk']['checkpoints'], cid)
                self.assertEqual({s['args']['record'] for s in hashed}, {'build/perf-gate/${run}/fixtures-record.json'},
                                 cid)


if __name__ == '__main__':
    unittest.main()
