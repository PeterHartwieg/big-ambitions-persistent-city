import copy
import importlib.util
import json
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import analyze  # noqa: E402
import make_gate_flow as gen  # noqa: E402
import report  # noqa: E402

_spec = importlib.util.spec_from_file_location('synthetic', HERE / 'fixtures' / 'synthetic.py')
synthetic = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(synthetic)
CONTRACT = analyze.load_contract()
FIXTURES = gen.load_inputs()[0]
REAL_CATALOGUE = gen.chunk_catalogue(*gen.load_inputs())
OPEN_FIXTURES = copy.deepcopy(FIXTURES)
del OPEN_FIXTURES['fixtures']['FT-F4-Declared']['existing']
CATALOGUE = gen.chunk_catalogue(OPEN_FIXTURES, *gen.load_inputs()[1:])
BY_ID = {c['id']: c for c in CATALOGUE}
REPORTING = [c for c in CATALOGUE if c['report']]
REQUIRED = [c['id'] for c in REPORTING if c['required']]
MEASUREMENTS = {
    'G9': dict(S5=dict(hours=[dict(real_s=66.0, unheld_real_s=66.0)], days=[dict(real_s=528.0, unheld_real_s=528.0)],
                       s1_s2_hold=True)),
    'G10': dict(L1=dict(samples_s=[20.0]), L2=dict(samples_ms=[12.0]), L3=dict(samples_s=[4.0]),
                L4=dict(real_s=30.0, reference_real_s=25.0, s1_s2_hold=True)),
    'G14': dict(R1=dict(heap_mb_per_day=[100.0, 101.0, 102.0], m1_p95_per_day=[0.5, 0.5, 0.5])),
}


def chunk_export(chunk_id, mod=0.5, drop=(), invalid=False, **header):
    header.setdefault('pc_config', BY_ID[chunk_id]['pc_config'])
    header.setdefault('settings_read_back', BY_ID[chunk_id]['settings_read_back'])
    windows = []
    for w in BY_ID[chunk_id]['windows']:
        if w['kind'] != 'window' or w['id'] in drop:
            continue
        candidate = w['build'] == 'candidate'
        extra = dict(condition=w['condition'], script=w['script'], arm=w['arm'], repetition=w['repetition'])
        if candidate and w['script'] == 'S-path':
            extra['density'] = dict(median_pedestrians=200, median_cars=40)
        window = synthetic.window(w['id'], build=w['build'], mod=[mod] * 100 if candidate else None, **extra)
        if invalid:
            window['receipts']['autosave'] = 'fail'
        windows.append(window)
    export = synthetic.export(windows, **header)
    for check, measurements in MEASUREMENTS.items():
        if check in BY_ID[chunk_id]['checks']:
            export['measurements'] = copy.deepcopy(measurements)
    return export


def presentation(fraction=0.995):
    aligned = fraction >= 0.99
    return dict(established=aligned, aligned=aligned, joined_fraction=fraction, clean_frames=1000,
                joined=round(fraction * 1000))


def segment_records(chunk_id, skip=(), invalid=(), joined_fraction=0.995):
    out = []
    for w in BY_ID[chunk_id]['windows']:
        if w['kind'] != 'segment' or w['id'] in skip:
            continue
        record = dict(id=w['id'], complete=True, valid=w['id'] not in invalid,
                      invalid_reasons=['receipt failed: autosave'] if w['id'] in invalid else [])
        if w['alignment']:
            record['presentation'] = presentation(joined_fraction)
        out.append(record)
    return out


def chunk_report(chunk_id, segments=None, **kw):
    r = analyze.analyze([chunk_export(chunk_id, **kw)], CONTRACT)
    records = segment_records(chunk_id) if segments is None else segments
    if records:
        r[report.SEGMENT_KEY] = records
    return r


FULL = {c['id']: chunk_report(c['id']) for c in REPORTING}


def named(reports, prefix=''):
    return [(f'{prefix}report-{cid}.json', r) for cid, r in reports.items()]


def roll(reports, prefix=''):
    return report.rollup(named(reports, prefix), CATALOGUE)


class RollupVerdictTests(unittest.TestCase):
    def test_full_matrix_gives_an_established_verdict(self):
        r = roll(FULL)
        self.assertEqual(r['overall'], analyze.PASS, {k: v for k, v in r['rows'].items() if v['verdict'] != 'pass'})
        self.assertEqual(r['open_required_chunks'], [])
        self.assertTrue(all(c['status'] == 'complete' for c in r['chunks']))
        for rid in ('M1', 'P1', 'P4', 'S1', 'S5', 'L1', 'L4', 'R1', 'dense_street'):
            self.assertEqual(r['rows'][rid]['verdict'], analyze.PASS, rid)
        self.assertEqual(r['secondary_arm_rows']['M1']['verdict'], analyze.PASS)
        self.assertEqual(r['format'], report.ROLLUP_FORMAT)

    def test_each_chunk_alone_is_not_established(self):
        for cid in ('G4.W-midnight.r1', 'G9', 'G14'):
            r = roll({cid: FULL[cid]})
            self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED, cid)

    def test_missing_chunk_stays_not_run_and_the_verdict_is_not_established(self):
        for missing in ('G13', 'G4.W-morning.r3', 'G9', 'G10', 'G2-G3'):
            reports = {k: v for k, v in FULL.items() if k != missing}
            r = roll(reports)
            self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED, missing)
            self.assertEqual(r['open_required_chunks'], [missing])
            status = {c['id']: c['status'] for c in r['chunks']}
            self.assertEqual(status[missing], report.NOT_RUN)
            not_run = [rid for rid, row in r['rows'].items() if row['verdict'] == report.NOT_RUN]
            for rid in not_run:
                self.assertIn(missing, r['rows'][rid]['reason'])
            if missing == 'G9':
                self.assertEqual(not_run, ['S5'])
            if missing == 'G10':
                self.assertEqual(not_run, ['L1', 'L2', 'L3', 'L4'])
            if missing.startswith('G4.'):
                self.assertIn('M1', not_run)
                self.assertIn('P4', not_run)
                self.assertEqual(r['rows']['dense_street']['verdict'], analyze.PASS)

    def test_dropped_w_idle_chunks_are_not_required(self):
        required = [c['id'] for c in REAL_CATALOGUE if c['report'] and c['required']]
        self.assertEqual(required, REQUIRED)
        self.assertEqual(len(required), 22)
        self.assertFalse([c['id'] for c in REAL_CATALOGUE if 'idle' in c['id']])
        self.assertEqual(len([c for c in required if c.startswith('G4.')]), 12)
        r = report.rollup(named(FULL), REAL_CATALOGUE)
        self.assertEqual(r['overall'], analyze.PASS)
        self.assertEqual(r['open_required_chunks'], [])
        self.assertFalse([c['id'] for c in r['chunks'] if 'idle' in c['id']])
        for missing in ('G4.W-midnight.r2', 'G4.W-morning.r1'):
            r = report.rollup(named({k: v for k, v in FULL.items() if k != missing}), REAL_CATALOGUE)
            self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED, missing)
            self.assertEqual(r['open_required_chunks'], [missing])

    def test_a_stray_w_idle_report_is_refused_like_any_unknown_chunk(self):
        for cid in ('G4.W-idle.r1', 'G4.W-idle.r2', 'G4.W-unknown.r1'):
            with self.assertRaises(analyze.Refused) as ctx:
                report.rollup(named(FULL) + [(f'report-{cid}.json', FULL['G4.W-midnight.r1'])], REAL_CATALOGUE)
            self.assertIn('name it report-<chunk id>.json', str(ctx.exception), cid)

    def test_report_only_chunk_does_not_block_the_verdict(self):
        reports = {k: v for k, v in FULL.items() if k != 'G4.W-evening-High.r1-r2'}
        r = roll(reports)
        self.assertEqual(r['overall'], analyze.PASS)
        self.assertEqual(r['secondary_arm_rows']['M1']['verdict'], report.NOT_RUN)

    def test_a_fail_in_any_chunk_dominates(self):
        reports = dict(FULL)
        reports['G4.W-evening.r2'] = chunk_report('G4.W-evening.r2', mod=8.0)
        r = roll(reports)
        self.assertEqual(r['rows']['M1']['verdict'], analyze.FAIL)
        self.assertIn('G4.W-evening.r2', r['rows']['M1']['reason'])
        self.assertEqual(r['overall'], analyze.FAIL)
        self.assertIn('M1', r['failed_rows'])
        partial = roll({'G4.W-evening.r2': reports['G4.W-evening.r2'], 'G9': FULL['G9']})
        self.assertEqual(partial['overall'], analyze.NOT_ESTABLISHED, 'a partial matrix publishes no final verdict')
        self.assertEqual(partial['rows']['M1']['verdict'], analyze.FAIL, 'the failure stays at row level')
        self.assertIn('M1', partial['failed_rows'])
        self.assertIn('Failed rows: ', report.render_rollup_markdown(partial))

    def test_a_fail_outside_the_rows_owner_still_fails(self):
        reports = dict(FULL)
        g9 = chunk_export('G9')
        g9['measurements']['S5']['days'][0]['real_s'] = 2000.0
        reports['G9'] = analyze.analyze([g9], CONTRACT)
        reports['G4.W-midnight.r1'] = copy.deepcopy(FULL['G4.W-midnight.r1'])
        reports['G4.W-midnight.r1']['rows']['L1'] = dict(verdict=analyze.FAIL, reason='synthetic')
        r = roll(reports)
        self.assertEqual(r['rows']['S5']['verdict'], analyze.FAIL)
        self.assertIn('G4.W-midnight.r1', r['rows']['L1']['reason'])

    def test_incomplete_chunk_report_establishes_nothing(self):
        dropped = next(w['id'] for w in BY_ID['G4.W-lunch.r1']['windows'] if w['kind'] == 'window')
        reports = dict(FULL)
        reports['G4.W-lunch.r1'] = chunk_report('G4.W-lunch.r1', drop=(dropped,))
        r = roll(reports)
        self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED)
        chunk = next(c for c in r['chunks'] if c['id'] == 'G4.W-lunch.r1')
        self.assertEqual(chunk['status'], 'incomplete')
        self.assertEqual(chunk['reports'][0]['missing_windows'], [dropped])
        self.assertIn('incomplete', r['rows']['M1']['reason'])

    def test_empty_segment_chunk_report_is_incomplete(self):
        segments = [w['id'] for w in BY_ID['G2-G3']['windows'] if w['kind'] == 'segment']
        self.assertEqual(len(segments), 5)
        for records, gap in (([], 'missing_segments'), (segment_records('G2-G3', invalid=(segments[0],)), 'invalid_segments')):
            r = roll(dict(FULL, **{'G2-G3': chunk_report('G2-G3', segments=records)}))
            self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED, gap)
            self.assertEqual(r['open_required_chunks'], ['G2-G3'])
            chunk = next(c for c in r['chunks'] if c['id'] == 'G2-G3')
            self.assertEqual(chunk['status'], 'incomplete')
            self.assertTrue(chunk['reports'][0][gap])
        for cid in ('G9', 'G10'):
            r = roll(dict(FULL, **{cid: chunk_report(cid, segments=[])}))
            self.assertEqual(r['open_required_chunks'], [cid])
        with self.assertRaises(analyze.Refused):
            roll(dict(FULL, **{'G2-G3': chunk_report('G2-G3', segments=[dict(id='G9a.speed1', complete=True,
                                                                              valid=True)])}))

    def test_g3_alignment_below_the_join_floor_keeps_g2_g3_open(self):
        self.assertEqual([w['id'] for w in BY_ID['G2-G3']['windows'] if w['alignment']], ['G3.alignment'])
        self.assertEqual([w['id'] for c in CATALOGUE for w in c['windows'] if w['alignment']], ['G3.alignment'])
        lying = [dict(r, presentation=dict(r['presentation'], established=True, aligned=True, joined_fraction=0.70))
                 if 'presentation' in r else r for r in segment_records('G2-G3')]
        without = [{k: v for k, v in r.items() if k != 'presentation'} for r in segment_records('G2-G3')]
        for records in (segment_records('G2-G3', joined_fraction=0.70), lying, without):
            r = roll(dict(FULL, **{'G2-G3': chunk_report('G2-G3', segments=records)}))
            self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED)
            self.assertEqual(r['open_required_chunks'], ['G2-G3'])
            chunk = next(c for c in r['chunks'] if c['id'] == 'G2-G3')
            self.assertEqual(chunk['reports'][0]['invalid_segments'], ['G3.alignment'])
        step = next(s for s in gen.build_chunk_flow(*gen.load_inputs(), 'G2-G3')['box_side'] if s['op'] == 'host.segments')
        self.assertEqual(step['args']['alignment_segments'], ['G3.alignment'])

    def test_one_invalid_mandatory_window_keeps_the_chunk_open(self):
        export = chunk_export('G4.W-midnight.r1')
        target = next(w for w in export['windows'] if w['build'] == 'candidate')
        target['receipts']['autosave'] = 'fail'
        single = analyze.analyze([export], CONTRACT)
        before = copy.deepcopy(single)
        self.assertEqual(sum(1 for w in single['windows'] if not w['valid']), 1)
        r = roll(dict(FULL, **{'G4.W-midnight.r1': single}))
        self.assertEqual(single, before, 'the analyzer report is not rewritten')
        self.assertEqual(r['overall'], analyze.NOT_ESTABLISHED)
        self.assertEqual(r['open_required_chunks'], ['G4.W-midnight.r1'])
        chunk = next(c for c in r['chunks'] if c['id'] == 'G4.W-midnight.r1')
        self.assertEqual(chunk['reports'][0]['invalid_windows'], [target['id']])
        self.assertEqual(r['windows'][[w['id'] for w in r['windows']].index(target['id'])]['valid'], False)

    def test_rerun_rule_is_deterministic(self):
        invalid = chunk_report('G4.W-midnight.r2', invalid=True)
        failing = chunk_report('G4.W-midnight.r2', mod=8.0)
        for first, second in ((invalid, FULL['G4.W-midnight.r2']), (FULL['G4.W-midnight.r2'], invalid)):
            items = named(FULL) + [('rerun/report-G4.W-midnight.r2.json', first), ('zz/report-G4.W-midnight.r2.json', second)]
            r = report.rollup(items, CATALOGUE)
            self.assertEqual(r['overall'], analyze.PASS, 'a valid rerun establishes the chunk')
            self.assertEqual(len(next(c for c in r['chunks'] if c['id'] == 'G4.W-midnight.r2')['reports']), 3)
        a = report.rollup(named(FULL) + [('rerun/report-G4.W-midnight.r2.json', failing)], CATALOGUE)
        b = report.rollup([('rerun/report-G4.W-midnight.r2.json', failing)] + named(FULL), CATALOGUE)
        self.assertEqual(a['overall'], analyze.FAIL, 'a passing rerun never hides a failure')
        self.assertEqual(json.dumps(a, sort_keys=True), json.dumps(b, sort_keys=True), 'input order does not matter')
        twice = report.rollup(named(FULL) + named({'G13': FULL['G13']}), CATALOGUE)
        self.assertEqual(len(next(c for c in twice['chunks'] if c['id'] == 'G13')['reports']), 1)

    def test_native_baseline_is_carried_through(self):
        reports = dict(FULL)
        export = chunk_export('G4.W-evening.r1')
        for w in export['windows']:
            if w['build'] == 'reference':
                w['presented_ms'] = [20.0] * 100
        reports['G4.W-evening.r1'] = analyze.analyze([export], CONTRACT)
        r = roll(reports)
        self.assertEqual(r['rows']['P1']['verdict'], analyze.NOT_ESTABLISHED)
        self.assertTrue(r['rows']['P1']['native_baseline'])
        self.assertEqual(r['sixty_fps'], analyze.NATIVE_BASELINE)


class RollupRefusalTests(unittest.TestCase):
    def test_decision8_identity_mismatch_is_refused(self):
        for field, value in (('game_build', 'other-build'), ('movement_state', 'F2d'), ('pc_dll_sha256', 'f' * 64),
                             ('machine', dict(synthetic.header()['machine'], cpu='other')),
                             ('pc_config', dict(BY_ID['G10']['pc_config'], GameClockFactor=1.0)),
                             ('settings_read_back', FIXTURES['declared_settings']['report_only_high'])):
            reports = dict(FULL)
            reports['G10'] = chunk_report('G10', **{field: value})
            with self.assertRaises(analyze.Refused) as ctx:
                roll(reports)
            self.assertIn(field, str(ctx.exception))
            self.assertIn('Decision 8', str(ctx.exception))

    def test_declared_g9_factor_and_high_arm_are_per_chunk(self):
        self.assertEqual(BY_ID['G9']['pc_config']['GameClockFactor'], 1.0)
        self.assertEqual(BY_ID['G4.W-evening-High.r1-r2']['settings_read_back']['preset'], 'High')
        self.assertEqual(roll(FULL)['overall'], analyze.PASS)
        for cid, field, value in (('G9', 'pc_config', FIXTURES['pc_config_defaults']),
                                  ('G4.W-evening-High.r1-r2', 'settings_read_back', FIXTURES['declared_settings']['primary'])):
            with self.assertRaises(analyze.Refused) as ctx:
                roll(dict(FULL, **{cid: chunk_report(cid, **{field: value})}))
            self.assertIn(field, str(ctx.exception))
        rounded = dict(BY_ID['G10']['pc_config'], GameClockFactor=0.33333)
        self.assertEqual(roll(dict(FULL, G10=chunk_report('G10', pc_config=rounded)))['overall'], analyze.PASS)

    def test_generated_headers_give_one_campaign_identity(self):
        def caps(cid):
            used = gen.build_chunk_flow(*gen.load_inputs(), cid)['run_header']['rig_capabilities']['used']
            return [dict(name=n, version='rig-1') for n in used]
        self.assertEqual(caps('G4.W-morning.r1'), caps('G10'))
        reports = {cid: chunk_report(cid, rig_capabilities=caps('G4.W-morning.r1')) for cid in FULL}
        reports['G10'] = chunk_report('G10', rig_capabilities=caps('G10'))
        self.assertEqual(roll(reports)['overall'], analyze.PASS)

    def test_contract_and_source_mismatch_are_refused(self):
        tampered = copy.deepcopy(FULL['G13'])
        tampered['contract_sha256'] = '0' * 64
        with self.assertRaises(analyze.Refused):
            roll(dict(FULL, G13=tampered))
        everywhere = {k: dict(v, contract_sha256='0' * 64) for k, v in FULL.items()}
        with self.assertRaises(analyze.Refused) as ctx:
            roll(everywhere)
        self.assertIn('frozen', str(ctx.exception))
        offline = {k: dict(v, source='offline') for k, v in FULL.items()}
        with self.assertRaises(analyze.Refused):
            roll(offline)
        v1 = {'G13': dict(FULL['G13'], contract='perf-gate/v1')}
        with self.assertRaises(analyze.Refused):
            roll(v1)

    def test_a_report_must_name_its_own_chunk(self):
        with self.assertRaises(analyze.Refused) as ctx:
            report.rollup([('report-G4.W-midnight.r2.json', FULL['G4.W-midnight.r1'])], CATALOGUE)
        self.assertIn('do not belong', str(ctx.exception))
        for name in ('report.json', 'report-G14.day1.json', 'report-fixtures.json', 'report-G11.json',
                     'report-G4.W-idle.r1.json'):
            with self.assertRaises(analyze.Refused):
                report.rollup([(name, FULL['G14'])], CATALOGUE)
        with self.assertRaises(analyze.Refused):
            report.rollup([], CATALOGUE)


class RollupCliTests(unittest.TestCase):
    def test_cli_writes_the_rollup_and_refuses_without_writing(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            for cid, r in FULL.items():
                (tmp / f'report-{cid}.json').write_text(json.dumps(r), encoding='utf-8')
            paths = [str(tmp / f'report-{cid}.json') for cid in FULL]
            out = subprocess.run([sys.executable, str(HERE / 'report.py'), '--rollup', *paths, '--json-out',
                                  str(tmp / 'rollup.json'), '--md-out', str(tmp / 'rollup.md')],
                                 capture_output=True, text=True)
            self.assertEqual(out.returncode, 0, out.stderr)
            self.assertTrue(out.stdout.startswith('pass:'), out.stdout)
            md = (tmp / 'rollup.md').read_text(encoding='utf-8')
            self.assertIn('**Overall: pass**', md)
            self.assertNotIn('idle', md)
            result = json.loads((tmp / 'rollup.json').read_text())
            self.assertEqual((result['overall'], result['open_required_chunks']), ('pass', []))
            (tmp / 'report-G4.W-idle.r1.json').write_text(json.dumps(FULL['G4.W-midnight.r1']), encoding='utf-8')
            out = subprocess.run([sys.executable, str(HERE / 'report.py'), '--rollup', *paths,
                                  str(tmp / 'report-G4.W-idle.r1.json'), '--json-out', str(tmp / 'r1.json'),
                                  '--md-out', str(tmp / 'r1.md')], capture_output=True, text=True)
            self.assertEqual(out.returncode, 2)
            self.assertIn('name it report-<chunk id>.json', out.stderr)
            self.assertFalse((tmp / 'r1.json').exists() or (tmp / 'r1.md').exists())
            bad = dict(FULL['G10'], header=dict(FULL['G10']['header'], game_build='other'))
            (tmp / 'report-G10.json').write_text(json.dumps(bad), encoding='utf-8')
            out = subprocess.run([sys.executable, str(HERE / 'report.py'), '--rollup', *paths, '--json-out',
                                  str(tmp / 'r2.json'), '--md-out', str(tmp / 'r2.md')], capture_output=True, text=True)
            self.assertEqual(out.returncode, 2)
            self.assertIn('REFUSED', out.stderr)
            self.assertFalse((tmp / 'r2.json').exists() or (tmp / 'r2.md').exists())
        finally:
            shutil.rmtree(tmp)

    def test_g11_flow_rolls_up_exactly_the_chunk_reports(self):
        flow = gen.build_chunk_flow(*gen.load_inputs(), 'G11')
        self.assertEqual(flow['steps'][0]['args']['inputs'], [c['report'] for c in REPORTING])
        self.assertIn('report.py --rollup-dir', flow['steps'][0]['args']['command'])

    def test_generated_g11_command_rolls_up_the_reports_present(self):
        argv = shlex.split(gen.build_chunk_flow(*gen.load_inputs(), 'G11')['steps'][0]['args']['command'])
        self.assertEqual(argv[1], 'tools/perf-gate/report.py')
        argv = [sys.executable, str(HERE / 'report.py')] + argv[2:]
        for absent, overall, expected in (('G4.W-evening-High.r1-r2', 'pass', []), ('G13', 'not established', ['G13'])):
            tmp = Path(tempfile.mkdtemp())
            try:
                for cid, r in FULL.items():
                    if cid != absent:
                        (tmp / f'report-{cid}.json').write_text(json.dumps(r), encoding='utf-8')
                outputs = [tmp / argv[argv.index(flag) + 1] for flag in ('--json-out', '--md-out')]
                outputs[0].write_text(json.dumps(dict(format='earlier rollup')), encoding='utf-8')
                (tmp / 'notes.txt').write_text('not a report', encoding='utf-8')
                out = subprocess.run(argv, cwd=tmp, capture_output=True, text=True)
                self.assertEqual(out.returncode, 0, out.stderr)
                result = json.loads(outputs[0].read_text())
                self.assertEqual(result['overall'], overall, absent)
                self.assertFalse([c for c in result['chunks'] if 'idle' in c['id']])
                self.assertEqual(sorted(result['open_required_chunks']), sorted(expected), absent)
                status = {c['id']: c['status'] for c in result['chunks']}
                self.assertEqual(status[absent], report.NOT_RUN)
                again = subprocess.run(argv, cwd=tmp, capture_output=True, text=True)
                self.assertEqual(again.returncode, 0, again.stderr)
                strict = subprocess.run([sys.executable, str(HERE / 'report.py'), '--rollup', str(outputs[0]),
                                         '--json-out', str(tmp / 'x.json'), '--md-out', str(tmp / 'x.md')],
                                        capture_output=True, text=True)
                self.assertEqual(strict.returncode, 2)
                self.assertIn('name it report-<chunk id>.json', strict.stderr)
                for stray, body in (('report-G4.W-idle.r1.json', json.dumps(FULL['G4.W-midnight.r1'])),
                                    ('report-G4.W-idle.r2.json', json.dumps(FULL['G4.W-midnight.r2'])),
                                    ('report-G4.unknown.json', 'not json'),
                                    ('report-rollup.json', json.dumps(dict(format='earlier rollup')))):
                    for o in outputs:
                        o.unlink()
                    (tmp / stray).write_text(body, encoding='utf-8')
                    out = subprocess.run(argv, cwd=tmp, capture_output=True, text=True)
                    self.assertEqual(out.returncode, 2, stray)
                    self.assertIn(f'REFUSED: {stray}: name it report-<chunk id>.json', out.stderr)
                    self.assertFalse([o for o in outputs if o.exists()], stray)
                    (tmp / stray).unlink()
                    self.assertEqual(subprocess.run(argv, cwd=tmp, capture_output=True, text=True).returncode, 0)
                only = Path(tempfile.mkdtemp())
                try:
                    (only / 'report-G4.W-idle.r1.json').write_text(json.dumps(FULL['G4.W-midnight.r1']), encoding='utf-8')
                    out = subprocess.run(argv, cwd=only, capture_output=True, text=True)
                    self.assertEqual(out.returncode, 2)
                    self.assertIn('report-G4.W-idle.r1.json', out.stderr)
                finally:
                    shutil.rmtree(only)
            finally:
                shutil.rmtree(tmp)


if __name__ == '__main__':
    unittest.main()
