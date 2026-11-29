import argparse
import json
import math
import re
import sys
from pathlib import Path


def _ms(value):
    return '-' if value is None else f'{value:.3f}'


def _verdict_cell(rows, rid):
    row = rows.get(rid)
    return '-' if not row else row['verdict']


def render_markdown(report):
    h = report['header']
    lines = [f"# Perf gate report ({report['contract']}, source={report['source']})", '',
             f"**Overall: {report['overall']}**" + (f" — {report['sixty_fps']}" if report['sixty_fps'] else ''), '',
             f"Contract SHA-256 `{report['contract_sha256']}`. Movement state `{h['movement_state']}`.", '',
             '## Header', '', '| Field | Value |', '| --- | --- |']
    for key, value in h.items():
        lines.append(f'| {key} | `{json.dumps(value, sort_keys=True)}` |')
    lines += ['', '## Row verdicts (primary arm)', '', '| Row | Verdict | Reason |', '| --- | --- | --- |']
    for rid, row in report['rows'].items():
        lines.append(f"| {rid} | {row['verdict']} | {row.get('reason', '')} |")
    if any(w['arm'] != 'primary' for w in report['windows']):
        lines += ['', '## Stress and report-only arms (M1, M2, S1, S2 judged; recorded, not in the overall verdict)', '',
                  '| Row | Verdict | Reason |', '| --- | --- | --- |']
        for rid, row in report['secondary_arm_rows'].items():
            lines.append(f"| {rid} | {row['verdict']} | {row.get('reason', '')} |")
    lines += ['', '## Windows', '',
              '| Window | Condition | Script | Build | Arm | Rep | Valid | Clean frames | Mod p95 / p99 / mean ms | Whole-frame p95 / max ms | Presented p95 / p99 ms | M1 | M3 | M4 | P1 | P2 | P3 | P4 | S1 | S2 | S3 | S4 | Dense | GC |',
              '| --- | --- | --- | --- | --- | --- | --- | ---: | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | ---: |']
    for w in report['windows']:
        p = w['presented'] or {}
        rows = w['rows']
        lines.append('| ' + ' | '.join(str(x) for x in [
            w['id'], w['condition'], w['script'], w['build'], w['arm'], w['repetition'], 'yes' if w['valid'] else 'no', w['clean_frames'],
            f"{_ms(w['mod_work']['p95_ms'])} / {_ms(w['mod_work']['p99_ms'])} / {_ms(w['mod_work']['mean_ms'])}",
            f"{_ms(w['whole_frame']['p95_ms'])} / {_ms(w['whole_frame']['max_ms'])}",
            f"{_ms(p.get('p95_ms'))} / {_ms(p.get('p99_ms'))}",
            *[_verdict_cell(rows, rid) for rid in ('M1', 'M3', 'M4', 'P1', 'P2', 'P3', 'P4', 'S1', 'S2', 'S3', 'S4')],
            w['density']['dense'], w['gc_collections']]) + ' |')
    invalid = [w for w in report['windows'] if not w['valid']]
    lines += ['', '## Invalid windows (kept, excluded from the verdict)', '']
    lines += [f"- `{w['id']}`: " + '; '.join(w['invalid_reasons']) for w in invalid] or ['None.']
    lines += ['', '## P4 pairs', '', '| Candidate | Reference | Verdict | Delta p95 / p99 ms | Reason |', '| --- | --- | --- | --- | --- |']
    for pair in report['pairs']:
        delta = pair['value'] or {}
        lines.append(f"| {pair['candidate']} | {pair['reference'] or '-'} | {pair['verdict']} | "
                     f"{_ms(delta.get('p95_ms'))} / {_ms(delta.get('p99_ms'))} | {pair['reason']} |")
    lines += ['', '## Pooled raw frames (never a percentile of percentiles)', '',
              '| Condition | Script | Build | Arm | Windows | Mod p95 / p99 ms | Presented p95 / p99 ms |', '| --- | --- | --- | --- | ---: | --- | --- |']
    for g in report['pooled']:
        p = g['presented'] or {}
        lines.append(f"| {g['condition']} | {g['script']} | {g['build']} | {g['arm']} | {len(g['windows'])} | "
                     f"{_ms(g['mod_work']['p95_ms'])} / {_ms(g['mod_work']['p99_ms'])} | {_ms(p.get('p95_ms'))} / {_ms(p.get('p99_ms'))} |")
    lines += ['', '## M2 spikes (mod-work >= 30 ms)', '',
              '| Window | Arm | Valid | Frame | Mod-work ms | Whole-frame ms | Component | GC | Advance ms (source) | Probe call GC / optional-stop ms | Slowest unit (source) |',
              '| --- | --- | --- | ---: | ---: | ---: | --- | ---: | --- | --- | --- |']
    for s in report['spikes']:
        call = s['advance_call'] or {}
        unit = s['advancement_unit']
        unit_text = 'n/a (outside advancement)' if unit is None else (
            f"{unit['unit_kind']} {unit['unit_ms']} ms, optional-stop {unit['optional_stop_ms']} ms, GC {unit['gc_count']} ({unit['source']})")
        if s['advance_ms'] is not None:
            advance = f"{_ms(s['advance_ms'])} ({s['advance_source']})"
        else:
            advance = 'unknown (timing unbound)' if s['advance_source'] == 'unknown' else 'none (scope bound)'
        lines.append(f"| {s['window']} | {s['arm']} | {'yes' if s['window_valid'] else 'no'} | {s['frame']} | {_ms(s['mod_work_ms'])} | {_ms(s['whole_frame_ms'])} | "
                     f"{s['component']} | {s['gc']} | {advance} | {call.get('gc_delta', '-')} / {call.get('optional_stop_ms', '-')} | {unit_text} |")
    if not report['spikes']:
        lines.append('| none | | | | | | | | | | |')
    lines += ['', '## Stalls (>= 50 ms)', '', '| Window | Kind | Frame or index | Interval ms | Classes |', '| --- | --- | --- | ---: | --- |']
    for s in report['stalls']:
        lines.append(f"| {s['window']} | {s['kind']} | {s.get('frame', s.get('index'))} | {_ms(s['interval_ms'])} | {', '.join(s['classes'])} |")
    if not report['stalls']:
        lines.append('| none | | | | |')
    lines += ['', '## Limits', ''] + [f'- {limit}' for limit in report['limits']] + ['']
    return '\n'.join(lines)


def write(report, json_path, md_path):
    json_path, md_path = Path(json_path), Path(md_path)
    json_path.parent.mkdir(parents=True, exist_ok=True)
    md_path.parent.mkdir(parents=True, exist_ok=True)
    json_path.write_text(json.dumps(report, indent=1) + '\n', encoding='utf-8')
    md_path.write_text(render_markdown(report), encoding='utf-8')


ROLLUP_FORMAT = 'perf-gate-rollup/v1'
PER_CHUNK_FIELDS = {'pc_config': 'pc_config', 'settings_read_back': 'settings_read_back'}
NOT_RUN = 'not run'
MEASUREMENT_CHECKS = {'S5': 'G9', 'L1': 'G10', 'L2': 'G10', 'L3': 'G10', 'L4': 'G10', 'R1': 'G14'}
WINDOW_ROW_KINDS = ('window', 'stalls', 'accounting', 'flag')
ROLLUP_RULE = [
    'Every chunk report is analyze.py output for one chunk, named report-<chunk id>.json; its windows must belong to that chunk.',
    'All reports share one campaign identity (every Decision 8 header field except pc_config and settings_read_back), contract, contract SHA-256 and source, or the rollup is refused.',
    'pc_config and settings_read_back must equal the chunk\'s declared effective rows (G9 runs GameClockFactor 1; the High-preset arm reads back High), or the rollup is refused.',
    'A row fails when any report fails it, in any chunk, including reruns and chunks outside the row.',
    'Otherwise a row passes when every chunk that measures it has a complete report that passes it; dense_street passes when one such chunk passes it.',
    'A chunk with no report is not run. A report is complete only when every gate window of the chunk is present and valid and every segment has a complete, valid segment record (G3.alignment also needs an established F4c join at >= 99% of clean frames); an incomplete report establishes nothing.',
    'Reruns: several reports for one chunk are all read; one complete passing report establishes that chunk, and a failure in any of them stays a failure. The same file given twice is read once.',
    'Overall: not established until every required chunk has a complete report, with failed rows kept at row level; then fail when any judged row fails, otherwise the analyzer\'s overall rule.',
]
SEGMENT_KEY = 'segments'


def _chunk_id(path):
    m = re.fullmatch(r'report-(.+)\.json', Path(path).name)
    return m.group(1) if m else None


def _responsibility(catalogue, contract):
    rows = {rid: [] for rid in [r['id'] for r in contract['rows']] + ['dense_street']}
    secondary = {rid: [] for rid in contract['windows']['secondary_arm_rows']}
    window_rows = [r['id'] for r in contract['rows'] if r['kind'] in WINDOW_ROW_KINDS]
    for ch in catalogue:
        if not ch['report']:
            continue
        gate = [w for w in ch['windows'] if w['kind'] == 'window']
        primary = [w for w in gate if w['arm'] == 'primary']
        candidates = [w for w in primary if w['build'] == 'candidate']
        if ch['required'] and candidates:
            for rid in window_rows:
                rows[rid].append(ch['id'])
            if any(w['build'] == 'reference' for w in primary):
                rows['P4'].append(ch['id'])
            if any(w['script'] in contract['density']['scripts'] for w in candidates):
                rows['dense_street'].append(ch['id'])
        if any(w['arm'] != 'primary' and w['build'] == 'candidate' for w in gate):
            for rid in secondary:
                secondary[rid].append(ch['id'])
        for rid, check in MEASUREMENT_CHECKS.items():
            if ch['required'] and check in ch['checks']:
                rows[rid].append(ch['id'])
    return rows, secondary


def _same(a, b):
    if isinstance(a, bool) or isinstance(b, bool):
        return a == b
    if isinstance(a, (int, float)) and isinstance(b, (int, float)):
        return math.isclose(a, b, rel_tol=1e-4, abs_tol=1e-9)
    if isinstance(a, dict) and isinstance(b, dict):
        return a.keys() == b.keys() and all(_same(a[k], b[k]) for k in a)
    return a == b


def _completeness(path, chunk, report):
    import analyze
    import present
    windows = {w['id']: w for w in report.get('windows', [])}
    gate = [w['id'] for w in chunk['windows'] if w['kind'] == 'window']
    segments = [w['id'] for w in chunk['windows'] if w['kind'] == 'segment']
    records = report.get(SEGMENT_KEY) or []
    if not isinstance(records, list) or not all(isinstance(x, dict) for x in records):
        raise analyze.Refused(f'{path}: {SEGMENT_KEY} must be a list of segment records')
    by_id = {x.get('id'): x for x in records}
    foreign = sorted(str(x) for x in set(by_id) - set(segments))
    if foreign:
        raise analyze.Refused(f"{path}: segment records {', '.join(foreign)} do not belong to chunk {chunk['id']}")
    aligned = {w['id'] for w in chunk['windows'] if w['kind'] == 'segment' and w.get('alignment')}

    def joined(record):
        p = record.get('presentation')
        if not isinstance(p, dict) or p.get('established') is not True or p.get('aligned') is not True:
            return False
        fraction = p.get('joined_fraction')
        return isinstance(fraction, (int, float)) and not isinstance(fraction, bool) and \
            fraction >= present.JOIN_MIN_FRACTION

    def done(x):
        r = by_id[x]
        return r.get('complete') is True and r.get('valid') is True and (x not in aligned or joined(r))
    return dict(missing_windows=[w for w in gate if w not in windows],
                invalid_windows=[w for w in gate if w in windows and windows[w].get('valid') is not True],
                missing_segments=[x for x in segments if x not in by_id],
                invalid_segments=[x for x in segments if x in by_id and not done(x)])


def _union_row(rid, responsible, entries, any_mode=False):
    import analyze
    found = [(e, e['rows'][rid]) for e in entries if rid in e['rows']]
    if rid == 'M2':
        count = sum(r.get('count', 0) for _, r in found)
        return dict(verdict=analyze.FLAG, count=count, reason=f'{count} flagged frames in valid windows across '
                                                               f'{len(found)} chunk reports')
    fails = [f"{e['chunk']} ({e['path']})" for e, r in found if r['verdict'] == analyze.FAIL]
    if fails:
        return dict(verdict=analyze.FAIL, reason='fails in ' + ', '.join(fails))
    if not responsible:
        return dict(verdict=analyze.NOT_ESTABLISHED, reason='no chunk measures this row')
    passed = {e['chunk'] for e, r in found if e['complete'] and r['verdict'] == analyze.PASS}
    seen = {e['chunk'] for e in entries}
    complete = {e['chunk'] for e in entries if e['complete']}
    if any_mode and passed & set(responsible):
        return dict(verdict=analyze.PASS, reason='passes in ' + ', '.join(c for c in responsible if c in passed))
    if not any_mode and all(c in passed for c in responsible):
        return dict(verdict=analyze.PASS, reason=f"passes in {len(responsible)} chunk{'s' if len(responsible) > 1 else ''}")
    missing = [c for c in responsible if c not in seen]
    if missing:
        return dict(verdict=NOT_RUN, reason='chunks not run: ' + ', '.join(missing))
    open_ = [c for c in responsible if c not in passed]
    reasons, baseline = [], True
    for c in open_:
        if c not in complete:
            reasons.append(f'{c}: incomplete report')
            baseline = False
            continue
        rows = [r for e, r in found if e['chunk'] == c and e['complete']]
        baseline = baseline and bool(rows) and all(r.get('native_baseline') for r in rows)
        reasons.append(f"{c}: " + ('; '.join(r.get('reason') or r['verdict'] for r in rows) or 'row missing'))
    return dict(verdict=analyze.NOT_ESTABLISHED, native_baseline=baseline, reason='not established in ' + ' | '.join(reasons))


def rollup(named_reports, catalogue=None):
    import analyze
    import make_gate_flow
    inputs = make_gate_flow.load_inputs()
    if catalogue is None:
        catalogue = make_gate_flow.chunk_catalogue(*inputs)
    by_id = {c['id']: c for c in catalogue}
    order = {c['id']: i for i, c in enumerate(catalogue)}
    if not named_reports:
        raise analyze.Refused('no chunk report')
    entries, seen_paths = [], set()
    for path, report in named_reports:
        key = str(Path(path).resolve())
        if key in seen_paths:
            continue
        seen_paths.add(key)
        chunk = _chunk_id(path)
        if chunk not in by_id or not by_id[chunk]['report']:
            raise analyze.Refused(f'{path}: name it report-<chunk id>.json with a chunk id from --list-chunks '
                                  'that writes a report')
        if not isinstance(report, dict) or report.get('format') != analyze.REPORT_FORMAT:
            raise analyze.Refused(f'{path}: not a {analyze.REPORT_FORMAT} report')
        expected = {w['id'] for w in by_id[chunk]['windows']}
        ids = [w['id'] for w in report.get('windows', [])]
        foreign = sorted(set(ids) - expected)
        if foreign:
            raise analyze.Refused(f"{path}: windows {', '.join(foreign)} do not belong to chunk {chunk}")
        gaps = _completeness(path, by_id[chunk], report)
        entries.append(dict(chunk=chunk, path=str(path), report=report, rows=report.get('rows') or {},
                            secondary=report.get('secondary_arm_rows') or {},
                            complete=not any(gaps.values()), **gaps))
    entries.sort(key=lambda e: (order[e['chunk']], e['path']))
    first = entries[0]['report']
    version = first.get('contract')
    if version != inputs[2]['contract'] or version not in analyze.FROZEN_CONTRACTS:
        raise analyze.Refused(f'{entries[0]["path"]}: contract {version!r} is not the chunked gate contract')
    contract = analyze.load_contract(analyze.FROZEN_CONTRACTS[version])
    fields = [f for f in contract['header']['required'] if f not in PER_CHUNK_FIELDS]
    for e in entries:
        r = e['report']
        diffs = [k for k in ('contract', 'contract_sha256', 'source') if r.get(k) != first.get(k)]
        diffs += [f for f in fields if (r.get('header') or {}).get(f) != (first.get('header') or {}).get(f)]
        if diffs:
            raise analyze.Refused(f"Decision 8 header identity differs between {entries[0]['path']} and {e['path']}: "
                                  + ', '.join(diffs))
        for field, key in PER_CHUNK_FIELDS.items():
            declared, got = by_id[e['chunk']][key], (r.get('header') or {}).get(field)
            if not _same(got, declared):
                raise analyze.Refused(f"Decision 8 header {field} in {e['path']} is {json.dumps(got, sort_keys=True)}, "
                                      f"not chunk {e['chunk']}'s declared {json.dumps(declared, sort_keys=True)}")
    if first.get('contract_sha256') != contract['_sha256']:
        raise analyze.Refused(f"contract SHA-256 {first.get('contract_sha256')} is not the frozen {version} file")
    if first.get('source') != 'native':
        raise analyze.Refused('the chunked gate rolls up native chunk sessions only; offline (F4e) reports stay separate')
    responsible, secondary_responsible = _responsibility(catalogue, contract)
    rows = {rid: _union_row(rid, responsible[rid], entries, any_mode=rid == 'dense_street') for rid in responsible}
    secondary_entries = [dict(e, rows=e['secondary']) for e in entries]
    secondary = {rid: _union_row(rid, secondary_responsible[rid], secondary_entries)
                 for rid in secondary_responsible}
    required = [c['id'] for c in catalogue if c['report'] and c['required']]
    status = {}
    for c in catalogue:
        mine = [e for e in entries if e['chunk'] == c['id']]
        status[c['id']] = (('complete' if any(e['complete'] for e in mine) else 'incomplete') if mine else NOT_RUN)
    open_chunks = [c for c in required if status[c] != 'complete']
    failed = [rid for rid, v in rows.items() if rid != 'M2' and v['verdict'] == analyze.FAIL]
    verdict = analyze.NOT_ESTABLISHED if open_chunks else analyze.overall(rows)
    baseline = any(v.get('native_baseline') for v in rows.values())

    def tagged(key):
        return [dict(item, chunk=e['chunk'], report=e['path']) for e in entries for item in e['report'].get(key) or []]
    return dict(format=ROLLUP_FORMAT, contract=version, contract_sha256=contract['_sha256'], source='native',
                rule=ROLLUP_RULE, identity={f: first['header'].get(f) for f in fields}, overall=verdict,
                sixty_fps=analyze.NATIVE_BASELINE if baseline else None,
                open_required_chunks=open_chunks, failed_rows=failed, rows=rows, secondary_arm_rows=secondary,
                chunks=[dict(id=c['id'], checks=c['checks'], estimated_minutes=c['estimated_minutes'],
                             required=c['required'], status=status[c['id']], report=c['report'],
                             pc_config=c['pc_config'], settings_read_back=c['settings_read_back'],
                             reports=[dict(path=e['path'], overall=e['report'].get('overall'), complete=e['complete'],
                                           missing_windows=e['missing_windows'], invalid_windows=e['invalid_windows'],
                                           missing_segments=e['missing_segments'],
                                           invalid_segments=e['invalid_segments'])
                                      for e in entries if e['chunk'] == c['id']])
                        for c in catalogue if c['report']],
                windows=[dict(id=w['id'], chunk=e['chunk'], report=e['path'], valid=w.get('valid'),
                              condition=w.get('condition'), script=w.get('script'), build=w.get('build'),
                              arm=w.get('arm'), repetition=w.get('repetition'))
                         for e in entries for w in e['report'].get('windows') or []],
                pairs=tagged('pairs'), spikes=tagged('spikes'), stalls=tagged('stalls'))


GAP_LABELS = (('missing_windows', 'missing'), ('invalid_windows', 'invalid'), ('missing_segments', 'no segment record'),
              ('invalid_segments', 'segment incomplete or invalid'))


def render_rollup_markdown(r):
    lines = [f"# Perf gate rollup ({r['contract']}, chunked)", '',
             f"**Overall: {r['overall']}**" + (f". {r['sixty_fps']}" if r['sixty_fps'] else ''), '',
             f"Contract SHA-256 `{r['contract_sha256']}`. Movement state `{r['identity'].get('movement_state')}`.", '']
    if r['open_required_chunks']:
        lines += ['Required chunks without a complete report: ' + ', '.join(r['open_required_chunks']) + '.', '']
    if r['failed_rows']:
        lines += ['Failed rows: ' + ', '.join(r['failed_rows']) + '.', '']
    lines += ['## Rule', ''] + [f'- {x}' for x in r['rule']]
    lines += ['', '## Chunks', '', '| Chunk | Checks | Est. min | Required | Status | Reports |', '| --- | --- | ---: | --- | --- | --- |']
    for c in r['chunks']:
        reports = '; '.join(f"`{x['path']}` {x['overall']}" + ('' if x['complete'] else ' (incomplete: ' + '; '.join(
            f"{label} {', '.join(x[key])}" for key, label in GAP_LABELS if x[key]) + ')') for x in c['reports']) or '-'
        lines.append(f"| {c['id']} | {', '.join(c['checks'])} | {c['estimated_minutes']} | "
                     f"{'yes' if c['required'] else 'no'} | {c['status']} | {reports} |")
    lines += ['', '## Row verdicts (primary arm)', '', '| Row | Verdict | Reason |', '| --- | --- | --- |']
    lines += [f"| {rid} | {row['verdict']} | {row.get('reason', '')} |" for rid, row in r['rows'].items()]
    lines += ['', '## Stress and report-only arms (recorded, not in the overall verdict)', '',
              '| Row | Verdict | Reason |', '| --- | --- | --- |']
    lines += [f"| {rid} | {row['verdict']} | {row.get('reason', '')} |" for rid, row in r['secondary_arm_rows'].items()]
    lines += ['', '## Identity (Decision 8)', '', '| Field | Value |', '| --- | --- |']
    lines += [f'| {k} | `{json.dumps(v, sort_keys=True)}` |' for k, v in r['identity'].items()]
    lines += ['', '## M2 spikes (mod-work >= 30 ms)', '', '| Chunk | Window | Valid | Frame | Mod-work ms | Component |',
              '| --- | --- | --- | ---: | ---: | --- |']
    lines += [f"| {s['chunk']} | {s['window']} | {'yes' if s['window_valid'] else 'no'} | {s['frame']} | "
              f"{_ms(s['mod_work_ms'])} | {s['component']} |" for s in r['spikes']] or ['| none | | | | | |']
    lines += ['', '## Stalls (>= 50 ms)', '', '| Chunk | Window | Kind | Frame or index | Interval ms | Classes |',
              '| --- | --- | --- | --- | ---: | --- |']
    lines += [f"| {s['chunk']} | {s['window']} | {s['kind']} | {s.get('frame', s.get('index'))} | "
              f"{_ms(s['interval_ms'])} | {', '.join(s['classes'])} |" for s in r['stalls']] or ['| none | | | | | |']
    return '\n'.join(lines) + '\n'


def main(argv=None):
    import analyze
    parser = argparse.ArgumentParser(description='Roll per-chunk perf-gate reports up into one verdict.')
    parser.add_argument('--rollup', nargs='+', type=Path, default=[], metavar='REPORT',
                        help='chunk reports written by analyze.py, named report-<chunk id>.json')
    parser.add_argument('--rollup-dir', type=Path, action='append', default=[], metavar='DIR',
                        help="read the chunk catalogue's report-<chunk id>.json files present in DIR; other files are "
                             'ignored (other report-*.json files are named on stderr) and absent chunks stay not run')
    parser.add_argument('--json-out', type=Path, required=True)
    parser.add_argument('--md-out', type=Path, required=True)
    args = parser.parse_args(argv)
    if not args.rollup and not args.rollup_dir:
        parser.error('give --rollup REPORT... or --rollup-dir DIR')
    try:
        named, ignored = [], []
        paths = list(args.rollup)
        catalogue = None
        if args.rollup_dir:
            import make_gate_flow
            catalogue = make_gate_flow.chunk_catalogue(*make_gate_flow.load_inputs())
        for d in args.rollup_dir:
            if not d.is_dir():
                raise analyze.Refused(f'{d}: not a directory')
            paths += [d / c['report'] for c in catalogue if c['report'] and (d / c['report']).is_file()]
            known = {c['report'] for c in catalogue if c['report']}
            ignored += sorted(p for p in d.glob('report-*.json') if p.name not in known)
        for path in paths:
            try:
                named.append((path, json.loads(path.read_text(encoding='utf-8-sig'))))
            except (OSError, ValueError) as e:
                raise analyze.Refused(f'{path}: {e}')
        result = rollup(named, catalogue)
        for path in ignored:
            print(f'IGNORED: {path}: no chunk from --list-chunks writes this report', file=sys.stderr)
    except analyze.Refused as refusal:
        print('REFUSED: ' + str(refusal), file=sys.stderr)
        return 2
    for out in (args.json_out, args.md_out):
        out.parent.mkdir(parents=True, exist_ok=True)
    args.json_out.write_text(json.dumps(result, indent=1) + '\n', encoding='utf-8')
    args.md_out.write_text(render_rollup_markdown(result), encoding='utf-8')
    print(f"{result['overall']}: {args.json_out} {args.md_out}")
    return 0


if __name__ == '__main__':
    sys.exit(main())
