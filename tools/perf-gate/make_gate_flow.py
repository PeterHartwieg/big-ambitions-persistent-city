"""Generate the F4 perf-gate rig flow (perf-gate-flow/v1) from fixtures.json, scripts/ and contract-v1.json.

python tools/perf-gate/make_gate_flow.py --out <flow.json> [--md-out <flow.md>] [--movement-state <label>]

Writes a flow; runs nothing. The batch fills the run header and each window's export labels. Every step names
its op, the checks it serves, its process and build, and the existing and pending rig capabilities it needs.
Plan: docs/plans/f4-perf-gate.md, Decisions 1, 2, 3 and 8, section 7 checks G1-G15.
"""
import argparse
import hashlib
import json
import math
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
FORMAT = 'perf-gate-flow/v1'
DEFAULT_FIXTURES = HERE / 'fixtures.json'
DEFAULT_SCRIPTS = HERE / 'scripts'
DEFAULT_CONTRACT = HERE / 'contract-v2.json'

EXISTING, PENDING = 'existing', 'pending'
CAPABILITIES = {
    'rig flow run': (EXISTING, 'process launch/stop, fixture copies, machine and rig identity, cleanup restore'),
    'rig flow run autosave guard': (EXISTING, 'record, disable and restore the autosave setting'),
    'health autosave_disabled': (EXISTING, 'read back that autosave is off'),
    'RIG-MODSET': (EXISTING, 'per-flow hashed DLL set transaction and restore'),
    'FT load': (EXISTING, ''), 'FT save': (EXISTING, ''), 'FT time': (EXISTING, ''), 'FT teleport': (EXISTING, ''),
    'FT state': (EXISTING, ''), 'FT console': (EXISTING, ''),
    'RIG-VIEW camera': (EXISTING, 'camera look_at along waypoints'),
    'RIG-VIEW screen_pos': (EXISTING, 'screen_pos list for body counts'),
    'RIG-WEEKS time_machine': (EXISTING, 'time-machine skip'),
    'Player.log collection': (EXISTING, 'Player.log lines and evidence in rig flow run'),
    'RIG-PCSTATE': (EXISTING, 'persistentcity:state_v1 SHA-256 read from the loaded city'),
    'RIG-PCSAVE': (EXISTING, "offline extraction of a save's persistentcity keys and native day, hour and fractional "
                             'minute'),
    'RIG-PERF-UNION': (PENDING, 'stage, arm, measure, stop and page-export the F4b probe through RIG-MODSET'),
    'RIG-PRESENT': (PENDING, 'ETW presentation trace bound to the game process, QPC timestamps, CSV export'),
    'RIG-FOREGROUND': (PENDING, 'focused foreground window at declared resolution, preset, vsync and cap, read back'),
    'RIG-PRIORITY': (PENDING, 'player at High priority and the dotnet contamination sampler as flow steps'),
    'RIG-SHOPFIX': (PENDING, 'complete staffed and stocked food shop built natively in a fresh head city'),
    'RIG-UI-SCRIPT': (PENDING, 'scripted pointer and keyboard input in a locked session'),
    'RIG-PCCONFIG': (PENDING, 'per-flow PC config rows (GameClockFactor, MaximumPedestrians, MaximumVehicles)'),
    'RIG-DRIVE': (PENDING, 'drive the owned car along a route (F2 plan)'),
    'RIG-PCFIX': (PENDING, 'pc-stress-10k@1 fixture (F5 plan)'),
    'RIG-SHOPEDIT': (PENDING, 'native price edit (F6a)'),
    'RIG-F4-PRODUCER': (PENDING, 'current-writer adaptation of produce_fixture.py (that tool pins schema 25 and FT E5b names)'),
}

OPS = {
    'rig.identity': ['rig flow run'], 'source.identity': ['rig flow run'], 'machine.read': ['rig flow run'],
    'game.build': ['rig flow run'], 'artifacts.hash': ['RIG-MODSET'], 'header.require': ['rig flow run'],
    'autosave.record_disable': ['rig flow run autosave guard'], 'autosave.verify_off': ['health autosave_disabled'],
    'autosave.restore': ['rig flow run autosave guard'], 'autosave.verify_restored': ['rig flow run autosave guard'],
    'autosave.snapshot': ['rig flow run autosave guard'], 'settings.snapshot': ['RIG-FOREGROUND'],
    'modset.snapshot': ['RIG-MODSET'],
    'settings.apply_readback': ['RIG-FOREGROUND'], 'settings.readback': ['RIG-FOREGROUND'],
    'settings.restore': ['RIG-FOREGROUND'],
    'priority.high': ['RIG-PRIORITY'], 'sampler.start': ['RIG-PRIORITY'], 'sampler.read': ['RIG-PRIORITY'],
    'sampler.stop': ['RIG-PRIORITY'],
    'process.launch': ['rig flow run'], 'process.stop': ['rig flow run'],
    'modset.apply': ['RIG-MODSET'], 'modset.restore': ['RIG-MODSET'],
    'pcconfig.record': ['RIG-PCCONFIG'], 'pcconfig.apply': ['RIG-PCCONFIG'], 'pcconfig.restore': ['RIG-PCCONFIG'],
    'fixture.produce': ['RIG-F4-PRODUCER'], 'fixture.shops': ['RIG-SHOPFIX'], 'fixture.stress': ['RIG-PCFIX'],
    'fixture.car': ['RIG-DRIVE'], 'fixture.anchors': ['FT state', 'RIG-VIEW screen_pos'],
    'fixture.copy': ['rig flow run'], 'fixture.hash': ['rig flow run'], 'fixture.remove_copies': ['rig flow run'],
    'fixture.verify_inputs': ['rig flow run'], 'fixture.record': ['rig flow run'],
    'fixture.record_verify': ['rig flow run'], 'pc.state': ['RIG-PCSTATE'],
    'pc.save_extract': ['RIG-PCSAVE'],
    'ft.load': ['FT load'], 'ft.save': ['FT save'], 'ft.time': ['FT time'], 'ft.teleport': ['FT teleport'],
    'ft.state': ['FT state'], 'ft.console': ['FT console'],
    'pc.readiness': ['FT state', 'FT console'], 'native.readiness': ['FT state', 'RIG-PERF-UNION'],
    'save_epoch.read': ['FT state'],
    'wait.real': [], 'wait.game': ['FT state'], 'wait.until_game_minute': ['FT state'],
    'probe.arm': ['RIG-PERF-UNION'], 'probe.status': ['RIG-PERF-UNION'], 'probe.measure_start': ['RIG-PERF-UNION'],
    'probe.measure_stop': ['RIG-PERF-UNION'], 'probe.page': ['RIG-PERF-UNION'], 'probe.heap': ['RIG-PERF-UNION'],
    'probe.disarm': ['RIG-PERF-UNION'],
    'trace.start': ['RIG-PRESENT'], 'trace.stop': ['RIG-PRESENT'], 'trace.export': ['RIG-PRESENT'],
    'script.run': [],
    'view.camera': ['RIG-VIEW camera'], 'view.screen_pos': ['RIG-VIEW screen_pos'],
    'log.physical_diagnostics': ['Player.log collection'], 'log.collect': ['Player.log collection'],
    'drive.enter': ['RIG-DRIVE'], 'drive.route': ['RIG-DRIVE'], 'drive.exit': ['RIG-DRIVE'],
    'ui.key': ['RIG-UI-SCRIPT'], 'ui.click': ['RIG-UI-SCRIPT'], 'ui.open_screen': ['RIG-UI-SCRIPT'],
    'shop.edit_price': ['RIG-SHOPEDIT'],
    'time_machine.skip': ['RIG-WEEKS time_machine'],
    'window.receipts': ['rig flow run'], 'rig.restore_files': ['rig flow run'], 'rig.lease': ['rig flow run'],
    'native.load_done': ['FT state'],
    'host.check_scopes': [], 'host.assemble_export': [], 'host.analyze': [], 'host.attribute': [],
    'trace.check': ['RIG-PRESENT'], 'priority.restore': ['RIG-PRIORITY'], 'host.rollup': [], 'host.segments': [],
}

PREP_AT = 'day 3 00:30'
LOAD_OPS = {'process.launch', 'ft.load', 'fixture.stress'}
START_OPS = {'trace.start', 'probe.measure_start'}
SAVE_OPS = {'ft.save'}
WINDOW_GROUP = 'gate-matrix'
F2D_COMMIT = 'ece4878'
I1_FIELDS = ['logical_population', 'business_load', 'calendar_pace', 'observed_body_load']
OBSERVED_FIELDS = ['observed_body_load']


class FlowError(Exception):
    pass


def minute_of(hhmm):
    h, m = hhmm.split(':')
    return int(h) * 60 + int(m)


def hhmm(minute):
    minute %= 24 * 60
    return f'{minute // 60:02d}:{minute % 60:02d}'


def console_args(op, args):
    if op != 'ft.console' or 'command' not in (args or {}):
        return args
    if 'line' in args:
        raise FlowError(f'ft.console step has both line and command: {args}')
    return {('line' if k == 'command' else k): v for k, v in args.items()}


def state_minute(existing):
    parts = existing['state_at'].split()
    if len(parts) != 3 or parts[0] != 'day' or parts[1] != '3':
        raise FlowError(f"existing fixture {existing['ft_save']!r}: state_at {existing['state_at']!r} is not 'day 3 HH:MM'")
    return minute_of(parts[2])


def existing_of(fixtures):
    return {name: spec['existing'] for name, spec in fixtures['fixtures'].items() if spec.get('existing')}


def capability_table(fixtures):
    skip = set() if existing_of(fixtures) else {'RIG-PCSTATE', 'RIG-PCSAVE'}
    return {n: dict(status=s, what=w) for n, (s, w) in CAPABILITIES.items() if n not in skip}


def capabilities_of(op):
    if op not in OPS:
        raise FlowError(f'unknown op {op!r}')
    names = OPS[op]
    return {EXISTING: sorted(n for n in names if CAPABILITIES[n][0] == EXISTING),
            PENDING: sorted(n for n in names if CAPABILITIES[n][0] == PENDING)}


def load_inputs(fixtures_path=DEFAULT_FIXTURES, scripts_dir=DEFAULT_SCRIPTS, contract_path=DEFAULT_CONTRACT):
    fixtures = json.loads(Path(fixtures_path).read_text(encoding='utf-8'))
    contract = json.loads(Path(contract_path).read_text(encoding='utf-8'))
    scripts = {}
    for path in sorted(Path(scripts_dir).glob('*.json')):
        script = json.loads(path.read_text(encoding='utf-8'))
        if script.get('format') != 'perf-gate-script/v1' or script.get('name') != path.stem:
            raise FlowError(f'{path.name}: not a perf-gate-script/v1 named {path.stem}')
        for part in ('setup', 'loop', 'teardown', 'samplers'):
            for step in script.get(part, []):
                capabilities_of(step['op'])
        scripts[path.stem] = script
    digest = hashlib.sha256()
    for path in [Path(fixtures_path), Path(contract_path)] + sorted(Path(scripts_dir).glob('*.json')):
        digest.update(path.name.encode() + b'\0' + path.read_bytes() + b'\0')
    return fixtures, scripts, contract, digest.hexdigest()


class Flow:
    def __init__(self, fixtures, scripts, contract):
        self.fixtures, self.scripts, self.contract = fixtures, scripts, contract
        self.steps, self.windows = [], []
        self.process = None
        self.process_count = 0
        self.process_info = {}
        self.armed = False
        self.window_in_process = 0
        w = contract['windows']
        pace = fixtures['declared_pace']
        self.min_clean = w['min_clean_real_seconds']
        self.warmup = w['warmup_real_seconds']
        planned = self.min_clean * (1 + fixtures['window_margin_fraction'])
        self.fast_pace = pace['real_seconds_per_game_minute'] * fixtures['fast_pace_fraction']
        self.span = math.ceil(round(planned / self.fast_pace, 6))
        self.planned = round(self.span * pace['real_seconds_per_game_minute'], 3)
        self.abort_after = round(self.planned * fixtures['abort_after_planned_fraction'], 3)
        self.lead = fixtures['checkpoint_lead_game_minutes']
        self.chunk = None
        self.run = '${run}'
        self.g1_lite_bodies = False
        self.load_factor = {}
        self.created = set()
        for name, spec in fixtures['fixtures'].items():
            existing = spec.get('existing')
            if not (spec['prepare'] or existing):
                continue
            self.created.update(self.checkpoint_name(name, minute) for minute in self.checkpoints(name)
                                if not existing or minute >= state_minute(existing))

    def add(self, op, checks, args=None, build=None, window=None, note=None, **extra):
        step = dict(id=f'{len(self.steps) + 1:04d}', op=op, checks=list(checks), process=self.process, build=build,
                    window=window, args=console_args(op, args) or {}, capabilities=capabilities_of(op))
        if note:
            step['note'] = note
        step.update(extra)
        self.steps.append(step)
        return step

    def checkpoint_name(self, fixture, minute):
        return f'{fixture}@d3-{hhmm(minute).replace(":", "")}'

    def checkpoints(self, fixture):
        spec = self.fixtures['fixtures'][fixture]
        minutes = {minute_of(self.fixtures['windows'][w]['start']) - self.lead for w in spec['windows']}
        minutes.update(minute_of(m) for m in spec['extra_checkpoints'])
        return sorted(minutes)

    def launch(self, checks, build, fixture, settings='primary', pc_config=None):
        self.process_count += 1
        self.process = self.process_count
        self.window_in_process = 0
        self.armed = False
        rows = dict(self.fixtures['pc_config_defaults'], **(pc_config or {})) if build == 'candidate' else 'n/a'
        self.process_info[self.process] = dict(build=build, fixture=fixture, settings=settings,
                                               pc_config=rows, checks=list(checks))
        mods = ('declared mod set with PersistentCity and the F4b probe' if build == 'candidate'
                else 'declared mod set without PersistentCity, with the F4b probe and pinned 0Harmony.dll')
        self.add('modset.apply', checks, dict(set=mods), build)
        if build == 'candidate':
            self.add('pcconfig.apply', checks, dict(rows=rows), build)
        self.add('process.launch', checks, dict(flags=['-agent-tests', '-rig-test'], profile='isolated Agent Tests'), build)
        self.add('autosave.verify_off', checks, dict(after='launch'), build)
        self.add('priority.high', checks, {}, build)
        self.add('settings.apply_readback', checks, dict(self.fixtures['declared_settings'][settings], focused=True), build)
        if build == 'candidate':
            self.add('ft.state', checks, dict(record='pc_config keys in effect', expect=rows), build)

    def end_process(self, checks):
        build = self.process_info[self.process]['build']
        if self.armed:
            self.add('probe.disarm', checks, {}, build)
            self.armed = False
        self.add('process.stop', checks, {}, build)
        self.process = None

    def load(self, checks, fixture, minute, factor):
        build = self.process_info[self.process]['build']
        if self.armed:
            self.add('probe.disarm', checks, dict(before='load'), build)
            self.armed = False
        self.load_factor[self.process] = factor
        source = self.checkpoint_name(fixture, minute)
        if source not in self.created:
            raise FlowError(f'{source} is not a checkpoint the fixtures chunk creates')
        copy = dict(source=source, disposable=True, never_save=build == 'reference')
        self.add('fixture.copy', checks, copy, build)
        self.add('ft.load', checks, dict(save=f'copy of {source}'), build)
        self.add('autosave.verify_off', checks, dict(after='load'), build)
        self.add('native.load_done', checks, dict(expect='native load finished (the probe refuses to arm during a load)'),
                 build)
        mode = 'candidate' if build == 'candidate' else 'reference'
        arm = dict(mode=mode, expected_scope_hash='${probe_manifest.expected_scope_hash}')
        if mode == 'reference':
            arm['factor'] = factor
        self.add('probe.arm', checks, arm, build)
        self.armed = True
        expect = ('coverage_complete true; no unexpected or unbindable rows' if mode == 'candidate'
                  else 'pace_shim active at factor; PC scopes n/a')
        self.add('probe.status', checks, dict(expect=expect), build)
        if self.g1_lite_bodies and build == 'candidate':
            self.g1_lite_bodies = False
            crowd = {k: v for k, v in self.process_info[self.process]['pc_config'].items() if k != 'GameClockFactor'}
            self.add('log.physical_diagnostics', ['G1-lite'],
                     dict(expect=dict(crowd, bodies='pedestrians and cars present at the next 60 s diagnostics line'),
                          rule='stop the chunk before timing when PhysicalEnabled is off or the caps differ'), build)

    def ready(self, checks):
        build = self.process_info[self.process]['build']
        if build == 'candidate':
            self.add('pc.readiness', checks, dict(expect='simulation ready; accounting text no longer says held',
                                                  record='L3 held seconds after load'), build)
        else:
            self.add('native.readiness', checks, dict(expect='native load finished; pace shim reports active'), build)

    @staticmethod
    def probe_label(wid):
        label = wid.replace('@', '_')
        if len(label) > 64:
            raise FlowError(f'probe label too long: {label}')
        return label

    def _open(self, checks, wid, build, trace=True, probe=True):
        self.add('autosave.verify_off', checks, dict(before='window'), build, wid)
        if build == 'candidate':
            self.add('save_epoch.read', checks, dict(record='SaveEpochDiagnostics.sequence at start'), build, wid)
        self.add('sampler.read', checks, dict(expect='no task-owned or foreign dotnet build or test active'), build, wid)
        self.add('settings.readback', checks, dict(expect='High priority, focused, declared resolution, preset, cap, vsync'),
                 build, wid)
        if trace:
            self.add('trace.start', checks, dict(window=self.probe_label(wid)), build, wid)
        if probe:
            self.add('probe.measure_start', checks, dict(window=self.probe_label(wid)), build, wid)

    def _close(self, checks, wid, build, trace=True, probe=True):
        if probe:
            self.add('probe.measure_stop', checks, {}, build, wid)
            self.add('probe.status', checks, dict(expect=dict(saves_in_window=0, scene_events_in_window=0),
                                                  note='native onSaveGame counter, reset at measure-start'), build, wid)
        if trace:
            self.add('trace.stop', checks, {}, build, wid)
        if build == 'candidate':
            self.add('save_epoch.read', checks, dict(expect='sequence unchanged since window start'), build, wid)
        self.add('sampler.read', checks, dict(expect='no dotnet activity during the window'), build, wid)
        if probe:
            self.add('probe.page', checks, dict(sections=['frames', 'ticks', 'holds', 'calls', 'diagnostics', 'scopes']),
                     build, wid)
        if trace:
            self.add('trace.export', checks, dict(format='csv'), build, wid)

    def _script_steps(self, script, part, build):
        return [dict(s, **({'args': console_args(s['op'], s['args'])} if 'args' in s else {}))
                for s in self.scripts[script].get(part, []) if build in s.get('builds', [build])]

    def _run(self, checks, wid, build, script, until, drain_s=30):
        loop = self._script_steps(script, 'loop', build)
        samplers = [dict(s, **({'args': console_args(s['op'], s['args'])} if 'args' in s else {}))
                    for s in self.scripts[script].get('samplers', [])]
        for s in samplers + loop:
            s['capabilities'] = capabilities_of(s['op'])
        samplers.append(dict(op='probe.page', args=dict(sections=['frames', 'ticks', 'diagnostics'], drain=True),
                             every_real_seconds=drain_s, capabilities=capabilities_of('probe.page'),
                             feeds='clean_real_seconds for the stop condition'))
        step = self.add('script.run', checks, dict(script=script, repeat_until_stop=True), build, wid,
                        loop=loop, samplers=samplers, until=until)
        for part in loop + samplers:
            for kind in (EXISTING, PENDING):
                step['capabilities'][kind] = sorted(set(step['capabilities'][kind]) | set(part['capabilities'][kind]))
        return step

    def window(self, checks, condition, script, arm, repetition, fixture, start_minute, factor, group=WINDOW_GROUP,
               min_clean=None, game_span=None, native_speed=1, prime=False, kind='window', gate_start=True,
               matched=False):
        build = self.process_info[self.process]['build']
        first = self.window_in_process == 0
        if first and not prime:
            raise FlowError('the first window of a process must be a discarded prime window')
        self.window_in_process += 1
        wid = (f'p{self.process:02d}-prime' if prime else
               f'{condition}.{script}.{arm}.{build}.r{repetition}')
        if prime and self.chunk:
            wid = f'{self.chunk}.{wid}'
        if any(w['id'] == wid for w in self.windows):
            raise FlowError(f'duplicate window id {wid}')
        self.add('ft.time', checks, dict(speed=native_speed), build, wid, phase='setup')
        for s in self._script_steps(script, 'setup', build):
            self.add(s['op'], checks, s.get('args'), build, wid, phase='setup')
        self.ready(checks)
        self.add('wait.real', checks, dict(seconds=self.warmup, discard=True, note='warm-up after readiness'), build, wid,
                 phase='warmup')
        if gate_start and not prime:
            self.add('wait.until_game_minute', checks,
                     dict(minute=start_minute, at=hhmm(start_minute), abort_if_past_by_minutes=1), build, wid,
                     phase='warmup')
        self._open(checks, wid, build)
        if prime:
            until = dict(all=[dict(real_seconds_at_least=self.fixtures['prime_window_real_seconds'])])
            clean_floor = None
        else:
            clean_floor = min_clean or self.min_clean
            if matched:
                until = dict(all=[dict(game_minutes_since_start_at_least=game_span)],
                             short_if_clean_real_seconds_below=clean_floor)
            else:
                until = dict(all=[dict(clean_real_seconds_at_least=clean_floor)])
                if game_span:
                    until['all'].append(dict(game_minutes_since_start_at_least=game_span))
            planned = max(clean_floor, game_span * self.fixtures['declared_pace']['real_seconds_per_game_minute']
                          / native_speed if game_span else 0)
            until['abort_after_real_seconds'] = round(max(self.abort_after, planned * 2), 3)
            until['on_abort'] = 'window aborted (short): reported, does not count'
        until['clean_frames'] = 'not diagnostic, partial, cross-frame or late-boundary; warm-up frames precede measure-start'
        self._run(checks, wid, build, script, until)
        for s in self._script_steps(script, 'teardown', build):
            self.add(s['op'], checks, s.get('args'), build, wid, phase='teardown')
        self._close(checks, wid, build)
        receipts = list(self.contract['receipts']['required'])
        na = self.contract['receipts']['reference_may_be_na'] if build == 'reference' else []
        self.add('window.receipts', checks, dict(required=receipts, may_be_na=na), build, wid)
        labels = dict(id=wid, probe_label=self.probe_label(wid), source='native', condition=condition, script=script,
                      build=build,
                      arm=arm if not prime else 'primary', repetition=repetition, native_speed=native_speed,
                      checkpoint_minute=start_minute, first_in_process=first,
                      game_span_minutes='${fill}', clean_real_seconds='${fill}', aborted='${fill}',
                      receipts='${fill}', density='${fill}', bodies='${fill}')
        if build == 'reference':
            labels['reference_pace_ratio'] = '${fill}'
        entry = dict(id=wid, kind='prime' if prime else kind, checks=list(checks), process=self.process, build=build,
                     fixture=fixture, script=script, export_group=group, prime=prime, first_in_process=first,
                     min_clean_real_seconds=clean_floor, game_span_minutes=game_span, factor=factor, matched=matched,
                     labels=labels)
        self.windows.append(entry)
        return entry

    def segment(self, checks, sid, group, until, probe=True, trace=True, script=None, native_speed=None, op_steps=(),
                latency=False):
        build = self.process_info[self.process]['build']
        if native_speed is not None:
            self.add('ft.time', checks, dict(speed=native_speed), build, sid, phase='setup')
        self._open(checks, sid, build, trace=trace, probe=probe)
        if script:
            self._run(checks, sid, build, script, until)
        else:
            for op, args in op_steps:
                self.add(op, checks, args, build, sid)
            self.add('wait.real' if 'real_seconds_at_least' in until else 'wait.game', checks,
                     dict(until=until), build, sid)
        self._close(checks, sid, build, trace=trace, probe=probe)
        self.windows.append(dict(id=sid, kind='segment', checks=list(checks), process=self.process, build=build,
                                 export_group=group, prime=False, first_in_process=False, until=until,
                                 latency=latency))


def preflight(f, movement_state, c=('G1',)):
    c = list(c)
    f.add('rig.identity', c, dict(record=['rig_commit', 'rig_overlay']))
    f.add('source.identity', c, dict(record=['source_commit', 'movement_state'], movement_state=movement_state,
                                     rule=f'movement=pre-F2d unless the candidate commit contains F2d ({F2D_COMMIT}, #169); '
                                          'then movement=F2d, or movement=F2e when F2e (#172) is also present'))
    f.add('artifacts.hash', c, dict(record=['pc_dll_sha256', 'probe_dll_sha256', 'expected_scope_list_hash', 'mod_set'],
                                    probe_manifest='build/perf-union-probe/build-manifest.json'))
    f.add('host.check_scopes', c, dict(command='python tools/perf-union-probe/check_scopes.py',
                                       expect='exit 0; expected list hash equals the manifest'))
    f.add('game.build', c, dict(record='game_build'))
    f.add('machine.read', c, dict(record=f.contract['header']['machine_fields']))


def preflight_profile(f, c=('G1',), settings='primary'):
    c = list(c)
    f.add('autosave.record_disable', c, dict(record='original setting, once'))
    f.add('autosave.verify_off', c, dict(after='disable'))
    f.add('settings.apply_readback', c, dict(f.fixtures['declared_settings'][settings], target='isolated profile preferences',
                                             note='every launch sets and reads these back again with focus'))
    f.add('pcconfig.record', c, dict(record='original PC config of the isolated profile, once'))
    f.add('sampler.start', c, dict(sampler='dotnet contamination sampler, whole batch'))


def produce_fixtures(f):
    produced = False
    for name, spec in f.fixtures['fixtures'].items():
        produce = spec.get('produce')
        if produce and not spec.get('existing'):
            produced = True
            f.add('fixture.produce', ['fixtures'], dict(produce, fixture=name), None, requires=dict(
                player_running=False, flow_lease_held=False))
    f.add('rig.lease', ['fixtures'], dict(action='acquire', note='after every producer has released its own lease'
                                          if produced else 'no producer runs: the gate fixture already exists'))
    if existing_of(f.fixtures):
        f.add('fixture.record', ['fixtures'], dict(
            fixtures_record_binding(f), action='invalidate',
            rule='delete any record at path right after the lease is acquired, before profile, tracer or source '
                 'steps, so a retry of this run that stops early leaves no usable record',
            on_failure='stop the chunk before any timing; run the on_stop steps'))


def save_checkpoint(f, c, name, minute):
    at = f'day 3 {hhmm(minute)}'
    f.add('ft.save', c, dict(save=f.checkpoint_name(name, minute), at=at, outside_windows=True), 'candidate')
    f.add('fixture.hash', c, dict(save=f.checkpoint_name(name, minute), record='fixtures[].provenance_hash'),
          'candidate')


SAVE_BOUNDARY_RULE = ('the cold-load extraction boundary, in the sequence of the Rig cold-load template: ft.load the '
                      'copy by name and pause it with a separate ft.time call as the next step; read the FT clock and '
                      'the live native clock (pcstate keys); extract the copy file\'s native day, hour and fractional '
                      'minute with pcsave while the copy is loaded and paused, which must lie inside the FT minute and '
                      'which the live native clock must equal exactly; let the load-time Clock retime commit at most '
                      'once and write its report while readiness is awaited; then verify the configured '
                      'GameClockFactor with a pcstate read of AccountingDiagnostics; then read both clocks again right '
                      'before the save, with no later retime commit or restart, where the native clock must equal the '
                      'copy extraction exactly; save the first checkpoint and extract its native day, hour and '
                      'fractional minute with pcsave while the city is still loaded, which must equal the copy '
                      'extraction exactly; pcsave needs a loaded city, so nothing is extracted before the load; the FT '
                      'clock reads whole minutes, the native clock catches drift inside 06:00, and the PC cold-load '
                      'digest of the reloaded first checkpoint must equal the one the receipts pinned')

EXTRACTION_OUTPUT = ('the flow runner pcsave summary (pcsave/<label>.summary.json): the native clock is its top-level '
                     'native; the raw RIG-PCSAVE take reply carries the same object at after.summary.native')

RETIME_COMMIT = 'Food reach at clock rate '
RETIME_RESTART = 'the retime restarts in slices'
RETIME_REPORT = ('Clock retime:', 'Clock retime allocation:', 'Clock retime frames:')
NATIVE_CLOCK = ('day', 'hour', 'minute')


def log_text(line):
    return line.split('] ', 1)[1] if line.startswith('[') and '] ' in line else line


def retime_lines(lines):
    texts = [log_text(x) for x in lines]
    commits = [t[len(RETIME_COMMIT):].split(' ', 1)[0] for t in texts if t.startswith(RETIME_COMMIT)]
    restarts = [t for t in texts if RETIME_RESTART in t]
    reports = {r for t in texts for r in RETIME_REPORT if t.startswith(r)}
    return commits, restarts, reports


def ft_clock(reply):
    return ((reply or {}).get('result') or {}).get('clock') or {}


def native_clock(reply):
    native = (reply or {}).get('native') or {}
    return tuple(native.get(k) for k in NATIVE_CLOCK)


def extraction_clock(extraction):
    extraction = extraction or {}
    if 'after' in extraction:
        extraction = (extraction.get('after') or {}).get('summary') or {}
    return native_clock(extraction)


def outside_ft_minute(state_at, native):
    day, hour, minute = native
    if None in native:
        return True
    d, at = state_at.removeprefix('day ').split(' ')
    h, m = (int(x) for x in at.split(':'))
    return day != int(d) or hour != h or not m <= minute < m + 1


def save_boundary_failures(state_at, factor, source, extraction, load_state, load_native, diagnostics,
                           readiness_lines, later_lines, boundary_state, boundary_native):
    out = []
    load_read, boundary_read = ft_clock(load_state), ft_clock(boundary_state)
    pinned = extraction_clock(source)
    checkpoint = extraction_clock(extraction)
    if None in pinned:
        out.append('the copy extraction has no native day, hour and minute')
    elif outside_ft_minute(state_at, pinned):
        out.append('the copy extraction is outside the pinned FT minute')
    if None in checkpoint:
        out.append('the extraction has no native day, hour and minute')
    if not load_read.get('paused'):
        out.append('the clock was not paused at the first read after the load')
    if f"day {load_read.get('day')} {load_read.get('time')}" != state_at:
        out.append('the clock moved between the load and the first read')
    if native_clock(load_native) != pinned:
        out.append('the native clock moved between the load and the pause')
    configured = ((diagnostics or {}).get('value') or {}).get('configuredCalendarFactor')
    if not isinstance(configured, (int, float)) or abs(configured - factor) > 1e-9:
        out.append('the configured GameClockFactor is not the declared one')
    commits, restarts, reports = retime_lines(readiness_lines)
    if len(commits) > 1:
        out.append('the load-time Clock retime committed more than once')
    if restarts:
        out.append('the load-time Clock retime restarted')
    if commits and reports != set(RETIME_REPORT):
        out.append('readiness ended before the load-time Clock retime wrote its report')
    commits, restarts, _ = retime_lines(later_lines)
    if commits or restarts:
        out.append('a Clock retime committed or restarted after readiness')
    if any(boundary_read.get(k) != load_read.get(k) for k in ('day', 'time', 'paused', 'speed')):
        out.append('the clock was unpaused, moved or changed speed before the save')
    if native_clock(boundary_native) != pinned:
        out.append('the native clock moved before the save')
    if None not in checkpoint and checkpoint != pinned:
        out.append('the checkpoint extraction does not equal the copy extraction')
    return out


def prepare_existing(f, name, spec):
    c = ['fixtures']
    ex = spec['existing']
    start = state_minute(ex)
    f.add('fixture.hash', c, dict(save=ex['ft_save'], rig_fixture=ex['rig_fixture'], expect_sha256=ex['sha256'],
                                  expect_bytes=ex['bytes'], sealed=ex['sealed'], record='fixtures[].source',
                                  content=dict(state_at=ex['state_at'], residents=ex['residents'], shops=ex['shops'],
                                               owned_car=ex['owned_car']),
                                  rule='read only: never write the source; the flow loads disposable copies',
                                  on_mismatch='stop the chunk before any timing; run the on_stop steps'))
    f.launch(c, 'candidate', name)
    f.add('fixture.copy', c, dict(source=ex['ft_save'], disposable=True, never_save=False,
                                  note='checkpoints are saved under their own names; the source is never written'),
          'candidate')
    factor = f.process_info[f.process]['pc_config']['GameClockFactor']
    day, at = ex['state_at'].removeprefix('day ').split(' ')
    copy = f"copy of {ex['ft_save']}"
    f.add('ft.load', c, dict(save=copy, rule=SAVE_BOUNDARY_RULE), 'candidate')
    f.add('ft.time', c, dict(pause=True, rule='the separate pause call the Rig cold-load receipts made as the next '
                                              'step after the load; ft.load takes only the save name'), 'candidate')
    f.add('autosave.verify_off', c, dict(after='load'), 'candidate')
    clock = f.add('ft.state', c, dict(record='load clock: the FT clock reply, result.clock (day, time as HH:MM with '
                                             'the minute truncated, paused, speed)',
                                      expect=dict(day=int(day), time=at, paused=True),
                                      rule=SAVE_BOUNDARY_RULE,
                                      on_mismatch='stop the chunk before any timing and publish no fixtures record; '
                                                  'run the on_stop steps'), 'candidate')
    load_native = f.add('pc.state', c, dict(
        action='keys', record='load native clock: the reply native (day, hour, minute)',
        boundary_of=clock['id'], rule=SAVE_BOUNDARY_RULE,
        on_mismatch='stop the chunk before any timing and publish no fixtures record; run the on_stop steps'),
        'candidate')
    source = f.add('pc.save_extract', c, dict(
        save=copy, consumes=EXTRACTION_OUTPUT, after_load_of=copy,
        record='copy native clock: native day, hour and minute (fractional) as serialized in the loaded copy file',
        expect=f"native day and hour equal to step {clock['id']}'s expected FT clock ({ex['state_at']}), the "
               'fractional minute at least that FT minute and below the next one (the FT clock truncates the '
               f"minute), and step {load_native['id']}'s reply native equal to it, compared exactly, fractional "
               'minute included',
        boundary_of=load_native['id'], rule=SAVE_BOUNDARY_RULE,
        requires='a loaded city: pcsave is refused at the main menu (ops_city_required), so it runs after the load '
                 'and pause; the copy file is not written before the checkpoint save, which uses its own name',
        read_only='pcsave copies the file before it deserializes it',
        on_mismatch='stop the chunk before any timing and publish no fixtures record; run the on_stop steps'),
        'candidate')
    readiness = f.add('pc.readiness', c, dict(
        expect='simulation ready; accounting text no longer says held', clock='paused',
        load_retime=dict(commit_line=RETIME_COMMIT, at_most=1,
                         rate_rule='the commit line counts the retime; its rate is recorded and not compared: the '
                                   'factor is verified by the AccountingDiagnostics read after readiness, and no '
                                   'absolute native MinutesMultiplier is read',
                         restart_line=RETIME_RESTART, restarts=0, report_lines=list(RETIME_REPORT),
                         wait='when a commit line appeared, readiness also waits for all three report lines; the '
                              'report, allocation, frames, degraded and over-bound report lines are one retime, '
                              'never a second one',
                         record='every Player.log line since the load that starts with "Clock retime" or contains '
                                'the commit or restart text'),
        on_mismatch='stop the chunk before the save and publish no fixtures record; run the on_stop steps'),
        'candidate')
    f.add('pc.state', c, dict(
        action='read', property='AccountingDiagnostics', after=readiness['id'], record='value.configuredCalendarFactor',
        expect=dict(configuredCalendarFactor=factor),
        rule='the configured GameClockFactor read from the PC runtime after readiness, once StartCityClock has applied '
             'it; before that the clock factor is still the default 1. The FT speed readback is MinutesMultiplier '
             'divided by the GameSpeed preference and does not give the native rate',
        on_mismatch='stop the chunk before the save and publish no fixtures record; run the on_stop steps'),
        'candidate')
    f.add('pc.state', c, dict(key='persistentcity:state_v1', read='persisted',
                              boundary='the loaded disposable copy after pc.readiness, before any time advance or save',
                              expect_sha256=ex['pc_persisted_state_sha256'],
                              note='the source as Rig 28 Nov e read it; the PC cold-load state is compared after '
                                   'the first checkpoint is reloaded',
                              on_mismatch='stop the chunk before any timing and publish no fixtures record; run the '
                                          'on_stop steps'), 'candidate')
    population = spec['expected_population']
    f.add('ft.console', c, dict(line='pc population manifest',
                                expect=dict(residents=ex['residents'], visitors_about=ex['visitors_about']),
                                on_mismatch='stop the chunk before any timing; run the on_stop steps',
                                source=population['source']), 'candidate')
    car = next((s for s in spec['prepare'] if s['op'] == 'fixture.car'), None)
    if car:
        drive = CAPABILITIES['RIG-DRIVE'][0]
        f.add('fixture.car', c, car.get('args'), 'candidate', for_checks=car.get('for_checks'), optional=True,
              on_missing_capability='skip this step and record "owned car not added"; never stops the chunk',
              note='RIG-DRIVE is pending; G6 S-drive and G13 S-session stay NOT RUN until an owned car exists',
              record='owned car not added' if drive == PENDING else 'owned car added')
    f.add('ft.state', c, dict(record='save boundary clock: the FT clock reply', boundary_of=clock['id'],
                              expect=f"paused, and day, time and speed equal to step {clock['id']}'s reply; no "
                                     f"'{RETIME_COMMIT}' or '{RETIME_RESTART}' Player.log line after step "
                                     f"{readiness['id']}; report lines of the load-time retime are allowed",
                              after_retime_of=readiness['id'],
                              rule=SAVE_BOUNDARY_RULE,
                              on_mismatch='stop the chunk before the save and publish no fixtures record; run the '
                                          'on_stop steps'), 'candidate')
    boundary_native = f.add('pc.state', c, dict(
        action='keys', record='save boundary native clock: the reply native (day, hour, minute)',
        expect=f"native day, hour and minute equal to step {source['id']}'s native in its pcsave summary, "
               'compared exactly, fractional minute included',
        boundary_of=source['id'], rule=SAVE_BOUNDARY_RULE,
        on_mismatch='stop the chunk before the save and publish no fixtures record; run the on_stop steps'),
        'candidate')
    save_checkpoint(f, c, name, start)
    survey = spec.get('survey')
    first = f.checkpoint_name(name, start)
    f.add('pc.save_extract', c, dict(
        save=first, consumes=EXTRACTION_OUTPUT, after_load_of=copy,
        record='first checkpoint native clock: native day, hour and minute (fractional) as serialized',
        expect=f"native day, hour and minute equal to step {source['id']}'s native in its pcsave summary, "
               'compared exactly, fractional minute included',
        boundary_of=boundary_native['id'], rule=SAVE_BOUNDARY_RULE,
        requires='a loaded city: pcsave is refused at the main menu (ops_city_required), so it runs in this process '
                 'right after the checkpoint save, as the Rig cold-load template does',
        read_only='pcsave copies the file before it deserializes it',
        on_mismatch='stop the chunk before any timing and publish no fixtures record; run the on_stop steps'),
        'candidate')
    f.add('fixture.copy', c, dict(source=first, disposable=True, never_save=True), 'candidate')
    f.add('ft.load', c, dict(save=f'copy of {first}'), 'candidate')
    f.add('autosave.verify_off', c, dict(after='load'), 'candidate')
    f.add('pc.readiness', c, dict(expect='simulation ready; accounting text no longer says held'), 'candidate')
    f.add('pc.state', c, dict(key='persistentcity:state_v1', read='persisted', extraction='pc_cold_load',
                              boundary=f'the loaded disposable copy of {first}, which this PC process saved right '
                                       'after the cold load of the source, after pc.readiness and before any time '
                                       'advance or save',
                              expect_sha256=ex['pc_cold_load_state_sha256'],
                              rule='the PC cold-load extraction: cold load the source, save, load that save, read '
                                   'its persisted state; Rig 28 Nov cold-load receipts pinned this digest',
                              on_mismatch='stop the chunk before any timing and publish no fixtures record; run the '
                                          'on_stop steps'), 'candidate')
    if survey:
        f.add('ft.time', c, dict(advance_to=survey['at'], speed=3), 'candidate')
        f.add('fixture.anchors', c, dict(anchors=survey['anchors'], survey_game_minutes=survey['game_minutes'],
                                         rule=survey['rule']), 'candidate')
    f.add('ft.load', c, dict(save=first), 'candidate')
    f.add('autosave.verify_off', c, dict(after='load'), 'candidate')
    for minute in f.checkpoints(name):
        if minute <= start:
            continue
        f.add('ft.time', c, dict(advance_to=f'day 3 {hhmm(minute)}', speed=3), 'candidate')
        save_checkpoint(f, c, name, minute)
    f.end_process(c)


def fixtures_record_path(f):
    return f'build/perf-gate/{f.run}/fixtures-record.json'


def fixtures_record_binding(f):
    out = dict(run=f.run, path=fixtures_record_path(f), complete=True, sources={})
    for name, spec in f.fixtures['fixtures'].items():
        ex = spec.get('existing')
        if ex:
            out['sources'][name] = dict(ft_save=ex['ft_save'], sha256=ex['sha256'],
                                        pc_persisted_state_sha256=ex['pc_persisted_state_sha256'])
    return out


RECORD_FIELDS = ('logical_population', 'business_load')


def record_field_sources(f):
    ex = existing_of(f.fixtures)['FT-F4-Declared']
    population = next(s['id'] for s in f.steps if s['op'] == 'ft.console'
                      and s['args'].get('line') == 'pc population manifest' and s['checks'] == ['fixtures'])
    load = next(s['id'] for s in f.steps if s['op'] == 'fixture.hash' and s['args'].get('save') == ex['ft_save'])
    return dict(logical_population=population, business_load=load)


def verify_inputs_args(f):
    return dict(sources=fixtures_record_binding(f)['sources'],
                expect='every source still has its pinned sha256 and was never written',
                on_failure='stop the chunk and publish no fixtures record; run the on_stop steps')


def publish_record(f, checks, verify):
    hashes = [s for s in f.steps if s['op'] == 'fixture.hash' and s['args'].get('record') == 'fixtures[].provenance_hash']
    f.add('fixture.record', checks, dict(
        fixtures_record_binding(f), action='publish', checkpoints=sorted(s['args']['save'] for s in hashes),
        checkpoint_hashes_from=[s['id'] for s in hashes],
        source_verified_by=[s['id'] for s in f.steps if s['op'] in ('fixture.hash', 'pc.state')
                            and 'expect_sha256' in s['args']],
        inputs_verified_by=[verify['id']],
        header_fields={k: dict(value_from=v) for k, v in record_field_sources(f).items()},
        rule='write only after every earlier step of this chunk passed: write the record to a temporary file beside '
             'path and rename it over path, so path holds either no record or a complete one; a stopped chunk '
             'publishes no record'))


def prepare_fixtures(f):
    for name, spec in f.fixtures['fixtures'].items():
        if spec.get('existing'):
            prepare_existing(f, name, spec)
            continue
        if not spec['prepare']:
            continue
        c = ['fixtures']
        f.launch(c, 'candidate', name)
        for s in spec['prepare']:
            f.add(s['op'], c, s.get('args'), 'candidate', for_checks=s.get('for_checks'))
            if s['op'] in LOAD_OPS:
                f.add('autosave.verify_off', c, dict(after=s['op']), 'candidate')
        survey = spec.get('survey')
        if survey:
            prep = f'{name}@prep'
            f.add('ft.save', c, dict(save=prep, at=PREP_AT, outside_windows=True), 'candidate')
            f.add('fixture.copy', c, dict(source=prep, disposable=True, never_save=True), 'candidate')
            f.add('ft.load', c, dict(save=f'copy of {prep}'), 'candidate')
            f.add('autosave.verify_off', c, dict(after='load'), 'candidate')
            f.add('ft.time', c, dict(advance_to=survey['at'], speed=3), 'candidate')
            f.add('fixture.anchors', c, dict(anchors=survey['anchors'], survey_game_minutes=survey['game_minutes'],
                                             rule=survey['rule']), 'candidate')
            f.add('ft.load', c, dict(save=prep), 'candidate')
            f.add('autosave.verify_off', c, dict(after='load'), 'candidate')
        for minute in f.checkpoints(name):
            at = f'day 3 {hhmm(minute)}'
            f.add('ft.time', c, dict(advance_to=at, speed=3), 'candidate')
            f.add('ft.save', c, dict(save=f.checkpoint_name(name, minute), at=at, outside_windows=True), 'candidate')
            f.add('fixture.hash', c, dict(save=f.checkpoint_name(name, minute), record='fixtures[].provenance_hash'),
                  'candidate')
        f.end_process(c)


def warm(f, checks, speed=1):
    build = f.process_info[f.process]['build']
    f.add('ft.time', checks, dict(speed=speed), build)
    f.ready(checks)
    f.add('wait.real', checks, dict(seconds=f.warmup, discard=True), build)


def g2_g3(f):
    factor = f.fixtures['declared_pace']['game_clock_factor']
    start = minute_of(f.fixtures['windows']['W-morning']['start'])
    c = ['G2']
    f.launch(c, 'candidate', 'FT-F4-Declared')
    f.load(c, 'FT-F4-Declared', start - f.lead, factor)
    f.window(c, 'G2', 'S-stationary', 'primary', 0, 'FT-F4-Declared', start, factor, group='g2-g3', prime=True)
    f.load(c, 'FT-F4-Declared', start - f.lead, factor)
    warm(f, c)
    for i in (1, 2):
        f.segment(c, f'G2.armed.{i}', 'g2-g3', dict(real_seconds_at_least=120))
        f.add('probe.disarm', c, {}, 'candidate')
        f.armed = False
        f.segment(c, f'G2.disarmed.{i}', 'g2-g3', dict(real_seconds_at_least=120), probe=False)
        f.add('probe.arm', c, dict(mode='candidate', expected_scope_hash='${probe_manifest.expected_scope_hash}'),
              'candidate')
        f.armed = True
    c = ['G3']
    f.load(c, 'FT-F4-Declared', start - f.lead, factor)
    warm(f, c)
    f.segment(c, 'G3.alignment', 'g2-g3', dict(clean_real_seconds_at_least=f.min_clean), script='S-path')
    f.end_process(c)


def window_checks(window, script):
    checks = {'S-stationary': ['G4'], 'S-path': ['G4', 'G5'] if window == 'W-evening' else ['G4'],
              'S-sweep': ['G5'], 'S-drive': ['G6'], 'S-manage': ['G7']}[script]
    if window in ('W-lunch', 'W-evening', 'W-midnight') and script in ('S-stationary', 'S-path'):
        checks = checks + ['G8']
    return checks


def abab(f, condition, window_name, scripts, arm, repetitions, fixture, factor, settings='primary', pc_config=None,
         builds=('reference', 'candidate'), checks=None, reps=None):
    start = minute_of(f.fixtures['windows'][window_name]['start'])

    def checks_of(script):
        return list(checks) if checks else window_checks(window_name, script)
    for rep in reps or range(1, repetitions + 1):
        for build in builds:
            process_checks = sorted({c for s in scripts for c in checks_of(s)})
            f.launch(process_checks, build, fixture, settings, pc_config if build == 'candidate' else None)
            f.load(process_checks, fixture, start - f.lead, factor)
            f.window(process_checks, condition, scripts[0], arm, rep, fixture, start, factor, prime=True)
            for script in scripts:
                if build not in f.scripts[script]['builds']:
                    continue
                f.load(checks_of(script), fixture, start - f.lead, factor)
                f.window(checks_of(script), condition, script, arm, rep, fixture, start, factor, game_span=f.span,
                         matched='reference' in builds)
            f.end_process(process_checks)


def matrix(f):
    factor = f.fixtures['declared_pace']['game_clock_factor']
    for name, w in f.fixtures['windows'].items():
        abab(f, name, name, w['scripts'], 'primary', w['repetitions'], 'FT-F4-Declared', factor)
    abab(f, 'W-evening@High', 'W-evening', ['S-path'], 'report-only', 2, 'FT-F4-Declared', factor,
         settings='report_only_high', checks=['G4'])


def g9(f):
    c = ['G9']
    fixture = 'FT-F4-FastestTraveller'
    base = f.fixtures['fixtures'][fixture]['base']
    cfg = f.fixtures['fixtures'][fixture]['pc_config']
    minute = minute_of('06:00')
    f.launch(c, 'candidate', fixture, pc_config=cfg)
    f.load(c, base, minute, cfg['GameClockFactor'])
    f.window(c, 'G9', 'S-stationary', 'primary', 0, fixture, minute, cfg['GameClockFactor'], group='g9', prime=True)
    f.load(c, base, minute, cfg['GameClockFactor'])
    warm(f, c)
    for speed, minutes in ((1, 60), (2, 60), (3, 60), (6, 240)):
        f.segment(c, f'G9a.speed{speed}', 'g9', dict(game_minutes_since_start_at_least=minutes), native_speed=speed)
    f.segment(c, 'G9a.time-machine-120', 'g9', dict(game_minutes_since_start_at_least=120), trace=False,
              op_steps=[('time_machine.skip', dict(game_minutes=120))])
    f.load(c, base, minute, cfg['GameClockFactor'])
    warm(f, c)
    f.segment(c, 'G9b.day-speed3', 'g9', dict(game_minutes_since_start_at_least=1440), native_speed=3)
    f.end_process(c)
    f.launch(c, 'reference', fixture)
    f.load(c, base, minute, cfg['GameClockFactor'])
    f.window(c, 'G9', 'S-stationary', 'primary', 0, fixture, minute, cfg['GameClockFactor'], group='g9', prime=True)
    f.load(c, base, minute, cfg['GameClockFactor'])
    warm(f, c)
    f.segment(c, 'G9c.reference-day-speed3', 'g9', dict(game_minutes_since_start_at_least=1440), native_speed=3)
    f.end_process(c)


def g13(f):
    c = ['G13']
    factor = f.fixtures['declared_pace']['game_clock_factor']
    minute = minute_of('10:00')
    f.launch(c, 'candidate', 'FT-F4-Declared')
    f.load(c, 'FT-F4-Declared', minute, factor)
    f.window(c, 'G13', 'S-session', 'primary', 0, 'FT-F4-Declared', minute, factor, group='g13', prime=True)
    f.load(c, 'FT-F4-Declared', minute, factor)
    f.window(c, 'G13-session', 'S-session', 'primary', 1, 'FT-F4-Declared', minute, factor, group='g13',
             min_clean=f.scripts['S-session']['min_real_seconds'], gate_start=False)
    f.end_process(c)


def g14(f):
    c = ['G14']
    factor = f.fixtures['declared_pace']['game_clock_factor']
    minute = minute_of('06:00')
    f.launch(c, 'candidate', 'FT-F4-Declared')
    f.load(c, 'FT-F4-Declared', minute, factor)
    f.window(c, 'G14', 'S-stationary', 'primary', 0, 'FT-F4-Declared', minute, factor, group='g14', prime=True)
    f.load(c, 'FT-F4-Declared', minute, factor)
    for day in (1, 2, 3):
        f.window(c, 'G14-soak', 'S-stationary', 'primary', day, 'FT-F4-Declared', minute, factor, group='g14',
                 game_span=1440, native_speed=3, gate_start=False)
        f.add('probe.heap', c, dict(record=f'R1.heap_mb_per_day[{day - 1}]', outside_windows=True), 'candidate')
    f.end_process(c)


def g15(f):
    factor = f.fixtures['declared_pace']['game_clock_factor']
    for name in f.fixtures['fixtures']['FT-F4-Stress10k']['windows']:
        abab(f, f'{name}@Stress10k', name, ['S-path'], 'stress', 1, 'FT-F4-Stress10k', factor, builds=('candidate',),
             checks=['G15'])


def g10(f, skip_warmup=False):
    c = ['G10']

    def before_skip(build):
        f.add('ft.time', c, dict(speed=1), build)
        if skip_warmup:
            f.add('wait.real', c, dict(seconds=f.warmup, discard=True,
                                       note='warm-up after the L1-L3 records, before the L4 skip'), build)
    factor = f.fixtures['declared_pace']['game_clock_factor']
    minute = minute_of('06:00')
    name = 'FT-F4-Declared'
    for label in ('cold start', 'fresh-process load'):
        f.launch(c, 'candidate', name)
        f.add('ft.state', c, dict(record=f'L1 start timestamp ({label})'), 'candidate')
        f.load(c, name, minute, factor)
        f.ready(c)
        f.add('ft.state', c, dict(record='L1 population active; L2 CompleteInitialization (F7a diagnostics); L3'),
              'candidate')
        if label == 'fresh-process load':
            f.load(c, name, minute, factor)
            f.ready(c)
            f.add('ft.state', c, dict(record='in-session reload: L2 activation and L3 held seconds'), 'candidate')
            before_skip('candidate')
            f.segment(c, 'G10.skip-120.candidate', 'g10', dict(game_minutes_since_start_at_least=120), trace=False,
                      op_steps=[('time_machine.skip', dict(game_minutes=120, record='L4 real_s'))], latency=True)
        f.end_process(c)
    f.launch(c, 'reference', name)
    f.load(c, name, minute, factor)
    f.ready(c)
    before_skip('reference')
    f.segment(c, 'G10.skip-120.reference', 'g10', dict(game_minutes_since_start_at_least=120), trace=False,
              op_steps=[('time_machine.skip', dict(game_minutes=120, record='L4 reference_real_s'))], latency=True)
    f.end_process(c)


def g11(f):
    c = ['G11']
    f.add('log.collect', c, dict(collect=['Player.log', 'RLO frame-diagnostic lines', 'fix-128 summary lines']))
    groups = sorted({w['export_group'] for w in f.windows})
    for g in groups:
        f.add('host.assemble_export', c, dict(group=g, format='perf-gate-export/v1', require_header=OBSERVED_FIELDS,
                                              inputs=['run_header', 'window labels', 'probe pages', 'trace CSV',
                                                      'measurements (S5, L1-L4, R1)']))
        f.add('host.attribute', c, dict(group=g, command='F4c attribute.py over presented and whole-frame intervals >= 50 ms',
                                        inputs=['probe pages', 'trace CSV', 'Player.log']))
        f.add('host.analyze', c, dict(group=g, command=f'python tools/perf-gate/analyze.py export-{g}.json '
                                                       f'--json-out report-{g}.json --md-out report-{g}.md'))


def cleanup(f):
    c = ['cleanup']
    if f.process is not None:
        f.end_process(c)
    leased = dict(on_stop_requires=dict(lease=BATCH_LEASE, started_any=[])) if existing_of(f.fixtures) else {}
    for op, args in (('process.stop', dict(note='no-op when no player is running')), ('sampler.stop', {}),
                     ('modset.restore', dict(to='original mod DLL set')),
                     ('pcconfig.restore', dict(rows='original PC config recorded in G1')),
                     ('settings.restore', dict(to='original resolution, preset, vsync, cap')),
                     ('autosave.restore', dict(to='original setting recorded in G1')), ('autosave.verify_restored', {}),
                     ('fixture.remove_copies', {}), ('fixture.verify_inputs', {}),
                     ('rig.restore_files', dict(restore='preexisting rig files and preferences'))):
        f.add(op, c, args, on_stop=True, **leased)
    release = dict(on_stop=True)
    if existing_of(f.fixtures):
        release['on_stop_requires'] = dict(lease=BATCH_LEASE, started_any=[],
                                           completed_any=retry_invalidation(f, c, dict(lease=BATCH_LEASE)))
    f.add('rig.lease', c, dict(action='release'), **release)


BATCH_LEASE = 'held by this batch'
FULL_BATCH_LEASE_RULE = ('; a step that names on_stop_requires.lease runs only while the batch holds the rig lease (its '
                         'rig.lease acquire completed and the lease is still its own): every cleanup step names it, so '
                         'a denied or lost lease skips the process stop, the restores, the copy removal, the record '
                         'deletion and the release, and the batch never touches a rig, a record or a lease that '
                         'another chunk owns; before the acquire the batch has only read')
FULL_BATCH_RECORD_RULE = ('the batch flow never publishes a fixtures record: it deletes any record of its run after '
                          'the lease and again in cleanup, and releases the lease only after one deletion completed, '
                          'so later chunks of this run find no record from it')


def run_header(f, movement_state, fallback=None):
    existing = f.fixtures['fixtures']['FT-F4-Declared'].get('existing')
    def by_op(op, contains=None):
        for s in f.steps:
            if s['op'] == op and (contains is None or contains in json.dumps(s['args'])):
                return s['id']
        if fallback and (op, contains) in fallback:
            return fallback[(op, contains)]
        raise FlowError(f'no step fills {op} {contains or ""}')
    filled = {
        'source_commit': by_op('source.identity'), 'pc_dll_sha256': by_op('artifacts.hash'),
        'probe_dll_sha256': by_op('artifacts.hash'), 'expected_scope_list_hash': by_op('artifacts.hash'),
        'game_build': by_op('game.build'), 'mod_set': by_op('artifacts.hash'), 'rig_commit': by_op('rig.identity'),
        'rig_overlay': by_op('rig.identity'), 'machine': by_op('machine.read'),
        'settings_read_back': by_op('settings.apply_readback'), 'pc_config': by_op('ft.state', 'pc_config'),
        'fixtures': by_op('fixture.hash'), 'contract_version': None, 'movement_state': by_op('source.identity'),
        'rig_capabilities': by_op('rig.identity'),
        'logical_population': by_op('ft.console', 'pc population manifest'),
        'business_load': by_op('fixture.hash', existing['ft_save']) if existing else by_op('fixture.shops'),
        'calendar_pace': None,
        'observed_body_load': by_op('script.run', 'S-path'),
    }
    header = {}
    for field in f.contract['header']['required'] + I1_FIELDS:
        header[field] = dict(value='${fill}', filled_by=filled[field],
                             required_at='export' if field in OBSERVED_FIELDS else 'preflight')
    header['contract_version'].update(value=f.contract['contract'])
    header['calendar_pace'].update(value=f.fixtures['declared_pace'], measured_by=by_op('probe.page'),
                                   note='declared pace at preflight; measured pace per window from probe clock reads')
    header['movement_state']['value'] = movement_state or '${fill}'
    header['machine']['fields'] = f.contract['header']['machine_fields']
    header['settings_read_back']['fields'] = f.contract['header']['settings_fields']
    header['settings_read_back']['declared'] = f.fixtures['declared_settings']['primary']
    header['pc_config']['declared'] = f.fixtures['pc_config_defaults']
    header['fixtures']['names'] = sorted(f.fixtures['fixtures'])
    if existing:
        header['fixtures']['existing_source'] = dict(
            fixture='FT-F4-Declared', **{k: existing[k] for k in ('ft_save', 'rig_fixture', 'sha256', 'bytes',
                                                                   'pc_persisted_state_sha256', 'pc_cold_load_state_sha256', 'state_at', 'sealed')})
    header['calendar_pace']['declared'] = f.fixtures['declared_pace']
    header['logical_population']['declared'] = f.fixtures['fixtures']['FT-F4-Declared']['expected_population']
    header['business_load']['declared'] = f.fixtures['fixtures']['FT-F4-Declared']['business_load']
    header['observed_body_load']['note'] = 'per window: bodies and density from the script samplers'
    header['rig_capabilities']['used'] = sorted({n for s in f.steps for k in (EXISTING, PENDING)
                                                for n in s['capabilities'][k]})
    return header


CHECK_ORDER = ['G1', 'fixtures', 'G2', 'G3', 'G4', 'G5', 'G6', 'G7', 'G8', 'G9', 'G13', 'G14', 'G15', 'G10', 'G11',
               'cleanup']


def check_summary(f, order=CHECK_ORDER):
    out = {}
    fixture_steps = {}
    for s in f.steps:
        if 'fixtures' in s['checks'] and s['process'] is not None:
            fixture_steps.setdefault(f.process_info[s['process']]['fixture'], []).append(s)

    def fixture_pending(fixture, check):
        return {n for s in fixture_steps.get(fixture, []) if s.get('for_checks') is None or check in s['for_checks']
                for n in s['capabilities'][PENDING]}
    for check in order:
        steps = [s for s in f.steps if check in s['checks']]
        pending = {n for s in steps for n in s['capabilities'][PENDING]}
        fixtures_used = {f.process_info[s['process']]['fixture'] for s in steps if s['process'] is not None}
        via_fixture = set()
        for fx in fixtures_used:
            via_fixture |= fixture_pending(fx, check)
            via_fixture |= fixture_pending(f.fixtures['fixtures'][fx].get('base'), check)
        out[check] = dict(steps=len(steps), windows=sum(1 for w in f.windows if check in w['checks']),
                          existing=sorted({n for s in steps for n in s['capabilities'][EXISTING]}),
                          pending=sorted(pending),
                          pending_via_fixture=sorted(via_fixture - pending) if check != 'fixtures' else [])
    return out


def estimate_real_seconds(f):
    cost = {'process.launch': 90, 'ft.load': 60, 'pc.readiness': 30, 'native.readiness': 10, 'fixture.produce': 180,
            'ft.save': 20, 'process.stop': 15}
    total = sum(cost.get(s['op'], 1) for s in f.steps)
    for s in f.steps:
        if s['op'] == 'wait.real' and 'seconds' in s['args']:
            total += s['args']['seconds']
    for w in f.windows:
        if w['kind'] == 'prime':
            total += f.fixtures['prime_window_real_seconds']
        elif w['kind'] == 'window':
            span = w['game_span_minutes']
            total += max(w['min_clean_real_seconds'], span * f.fixtures['declared_pace']['real_seconds_per_game_minute']
                         / w['labels']['native_speed'] if span else 0)
    return round(total)


def build_flow(fixtures, scripts, contract, inputs_sha256, movement_state=None, run_id=None):
    fixtures = _with_run_id(fixtures, run_id)
    f = Flow(fixtures, scripts, contract)
    f.run = run_id or f.run
    preflight(f, movement_state)
    produce_fixtures(f)
    preflight_profile(f)
    prepare_fixtures(f)
    f.add('header.require', ['G1'], dict(fields=[x for x in contract['header']['required'] + I1_FIELDS
                                                 if x not in OBSERVED_FIELDS],
                                         on_missing='stop the batch before timing; run the on_stop steps'))
    g2_g3(f)
    matrix(f)
    g9(f)
    g13(f)
    g14(f)
    g15(f)
    g10(f)
    g11(f)
    cleanup(f)
    pending_index = {}
    for s in f.steps:
        for n in s['capabilities'][PENDING]:
            pending_index.setdefault(n, []).append(s['id'])
    out = {
        'format': FORMAT,
        'plan': 'docs/plans/f4-perf-gate.md, Decisions 1, 2, 3 and 8; section 7',
        'contract_version': contract['contract'],
        'inputs_sha256': inputs_sha256,
        'runs_nothing': 'This file is a flow description. The batched rig executes it; the generator does not.',
        'rules': dict(min_clean_real_seconds=f.min_clean, warmup_real_seconds=f.warmup,
                      window_game_span_minutes=f.span, window_planned_real_seconds=f.planned,
                      window_abort_after_real_seconds=f.abort_after, checkpoint_lead_game_minutes=f.lead,
                      order='ABAB per condition: repetition r runs reference then candidate',
                      first_window_per_process='discarded prime window',
                      matched_stop='matched windows stop at the game span only; a window below the clean floor is short',
                      on_stop='if the batch stops early, run every step with on_stop true, in order' + (
                          ON_STOP_RECORD_RULE.replace('the fixtures chunk', 'the batch') + FULL_BATCH_LEASE_RULE
                          if existing_of(f.fixtures) else ''),
                      autosave='recorded and disabled in G1; verified off after every launch and load and before every window; restored at cleanup',
                      saves='only in fixture preparation, outside windows; the reference arm never saves',
                      excluded=dict(G12='save-specific segment, requested separately (F7 plan section 7); never in this flow')),
        'capabilities': capability_table(f.fixtures),
        'run_header': run_header(f, movement_state),
        'checks': check_summary(f),
        'pending_capabilities': pending_summary(f, pending_index),
        'processes': [dict(process=p, **i) for p, i in sorted(f.process_info.items())],
        'windows': f.windows,
        'estimated_real_seconds': estimate_real_seconds(f),
        'steps': f.steps,
    }
    if existing_of(f.fixtures):
        out['rules']['fixtures_record'] = FULL_BATCH_RECORD_RULE
    return out


def pending_summary(f, pending_index):
    optional = {s['id'] for s in f.steps if s.get('optional')}
    out = {}
    for n, ids in sorted(pending_index.items()):
        out[n] = dict(steps=len(ids), first=ids[0])
        if all(i in optional for i in ids):
            out[n]['optional_only'] = True
    return out


CHUNK_MAX_MINUTES = 70
CHUNK_TARGET = '60-70 real minutes per independent PC session'
G4_SCRIPTS = ('S-stationary', 'S-path')
REPS_PER_EXTRA_CHUNK = 2
SKIP_REAL_SECONDS = 60
G14_ONE_SESSION = ('G14 runs as one chunk: its 3 soak days share one game process, because splitting the days '
                   'across sessions resets the managed heap and R1 can no longer be judged')
CHUNK_LONG = {'G14': G14_ONE_SESSION}
ROLLUP_REPORTS_RULE = 'every PC chunk with gate windows writes report-<chunk id>.json; G11 rolls them up'


def _with_run_id(fixtures, run_id):
    if run_id is None:
        return fixtures
    if not re.fullmatch(r'[A-Za-z0-9-]{1,24}', run_id):
        raise FlowError(f'run id {run_id!r}: use 1-24 letters, digits or hyphens')
    return json.loads(json.dumps(fixtures).replace('${run}', run_id))


def chunk_bodies(fixtures):
    factor = fixtures['declared_pace']['game_clock_factor']
    out = [('fixtures', None), ('G2-G3', g2_g3)]
    extra = []
    for name, w in fixtures['windows'].items():
        scripts = [x for x in w['scripts'] if x in G4_SCRIPTS]
        for rep in range(1, w['repetitions'] + 1):
            out.append((f'G4.{name}.r{rep}', lambda f, name=name, scripts=scripts, rep=rep: abab(
                f, name, name, scripts, 'primary', rep, 'FT-F4-Declared', factor, reps=(rep,))))
        for script in w['scripts']:
            if script in G4_SCRIPTS:
                continue
            check = window_checks(name, script)[0]
            for first in range(1, w['repetitions'] + 1, REPS_PER_EXTRA_CHUNK):
                reps = tuple(range(first, min(first + REPS_PER_EXTRA_CHUNK, w['repetitions'] + 1)))
                extra.append((f'{check}.{name}.{script}.r{reps[0]}-r{reps[-1]}',
                              lambda f, name=name, script=script, reps=reps: abab(
                                  f, name, name, [script], 'primary', reps[-1], 'FT-F4-Declared', factor, reps=reps)))
    out.append(('G4.W-evening-High.r1-r2', lambda f: abab(f, 'W-evening@High', 'W-evening', ['S-path'], 'report-only', 2,
                                                          'FT-F4-Declared', factor, settings='report_only_high',
                                                          checks=['G4'])))
    out += sorted(extra, key=lambda e: (CHECK_ORDER.index(e[0].split('.')[0]), e[0]))
    out += [('G9', g9), ('G13', g13), ('G14', g14), ('G10', lambda f: g10(f, skip_warmup=True)), ('G11', None)]
    return out


def g1_lite(f, movement_state, checkpoints, fixtures_chunk, settings='primary'):
    c = ['G1-lite']
    preflight(f, movement_state, c)
    if fixtures_chunk:
        produce_fixtures(f)
    else:
        f.add('rig.lease', c, dict(action='acquire', note='this chunk holds its own lease and releases it at its end'))
    for op, what in (('autosave.snapshot', 'original autosave setting of the isolated profile'),
                     ('settings.snapshot', 'original resolution, preset, vsync and cap of the isolated profile'),
                     ('modset.snapshot', 'original mod DLL set')):
        f.add(op, c, dict(record=what, before='any change this chunk makes'))
    preflight_profile(f, c, settings)
    next(s for s in f.steps if s['op'] == 'sampler.start')['args']['sampler'] = 'dotnet contamination sampler, whole chunk'
    f.add('trace.check', c, dict(expect='PresentMon-class presentation tracer installed and startable',
                                 record='tracer version for rig_capabilities'))
    existing = existing_of(f.fixtures)
    if checkpoints and existing:
        f.add('fixture.record_verify', c, dict(fixtures_record_binding(f), checkpoints=checkpoints,
                                               imports=list(RECORD_FIELDS),
                                               expect='the record exists at path, is complete, names this run and '
                                                      'these source hashes, lists every checkpoint and carries a '
                                                      'value for every imported header field',
                                               on_mismatch='stop the chunk before timing; run the on_stop steps'))
    for save in checkpoints:
        if existing:
            args = dict(save=save, record=fixtures_record_path(f), expect=f'the sha256 of {save} in {fixtures_record_path(f)}')
        else:
            args = dict(save=save, expect='provenance hash recorded by the fixtures chunk')
        f.add('fixture.hash', c, dict(args, on_mismatch='stop the chunk before timing; run the on_stop steps'))


def header_require(f, checks):
    f.add('header.require', checks, dict(fields=[x for x in f.contract['header']['required'] + I1_FIELDS
                                                 if x not in OBSERVED_FIELDS],
                                         on_missing='stop the chunk before timing; run the on_stop steps'))


RESTORE_STEPS = (
    ('log.collect', None, ('process.launch',), None),
    ('process.stop', dict(note='no-op when no player is running'), ('process.launch',), None),
    ('trace.stop', dict(note='stop PresentMon; no-op when no trace is running'), ('trace.start',), None),
    ('sampler.stop', {}, ('sampler.start',), None),
    ('priority.restore', dict(to='original priority of every process this chunk raised; no-op after process.stop'),
     ('priority.high',), None),
    ('modset.restore', dict(to="original mod DLL set recorded by this chunk's modset.snapshot"), ('modset.apply',),
     'modset.snapshot'),
    ('pcconfig.restore', dict(rows="original PC config recorded in this chunk's G1-lite"), ('pcconfig.apply',),
     'pcconfig.record'),
    ('settings.restore', dict(to="original resolution, preset, vsync, cap recorded by this chunk's settings.snapshot"),
     ('settings.apply_readback',), 'settings.snapshot'),
    ('autosave.restore', dict(to="original setting recorded by this chunk's autosave.snapshot"),
     ('autosave.record_disable',), 'autosave.snapshot'),
    ('autosave.verify_restored', {}, ('autosave.record_disable',), 'autosave.snapshot'),
    ('fixture.remove_copies', dict(keep='window checkpoints saved by the fixtures chunk'), ('fixture.copy',), None),
    ('fixture.verify_inputs', {}, ('fixture.copy',), None),
    ('rig.restore_files', dict(restore='preexisting rig files and preferences this chunk snapshotted after acquiring '
                                       'the lease'), (), None),
    ('rig.lease', dict(action='release'), (), None),
)
ON_STOP_RULE = ('if the chunk stops early, run the on_stop steps in order, each only while this chunk holds the rig '
                'lease (its rig.lease acquire completed and the lease is still its own) and only when it started '
                'one of the step\'s on_stop_requires.started_any ops (none listed: the lease alone); a step counts '
                'as started once the runner begins it, before it reports completion, so a launch, trace start or '
                'settings apply that timed out is still stopped or restored; a restore that names '
                'on_stop_requires.snapshot runs only when that snapshot step completed, and the snapshot steps run '
                'before the first change they cover, so a restore never needs a snapshot that does not exist; a '
                'skipped or failed restore does not stop the later on_stop steps; a denied or lost lease runs none '
                'of them; the lease release is last')
ON_STOP_RECORD_RULE = ('; a step that names on_stop_requires.completed_any runs only after one of those steps '
                       'completed, so the fixtures chunk keeps its lease when neither record invalidation completed')


def chunk_restore(f, chunk_id, publish=False):
    c = ['restore']
    if f.process is not None:
        f.end_process(c)
    tail = []
    for op, args, opened, snapshot in RESTORE_STEPS:
        if op == 'log.collect':
            args = dict(collect=['Player.log', 'RLO frame-diagnostic lines', 'fix-128 summary lines'], chunk=chunk_id)
        requires = dict(lease='held by this chunk', started_any=list(opened))
        if snapshot:
            requires['snapshot'] = snapshot
        if publish and op == 'fixture.verify_inputs':
            tail.append((op, dict(args, **verify_inputs_args(f)), requires))
            continue
        if publish and op == 'rig.lease':
            invalidations = retry_invalidation(f, c, dict(lease='held by this chunk'))
            for vop, vargs, vrequires in tail:
                verify = f.add(vop, c, vargs, on_stop=True, on_stop_requires=vrequires)
            publish_record(f, ['fixtures'], verify)
            requires['completed_any'] = invalidations
        f.add(op, c, args, on_stop=True, on_stop_requires=requires)


def retry_invalidation(f, checks, requires=None):
    first = next(s for s in f.steps if s['op'] == 'fixture.record' and s['args']['action'] == 'invalidate')
    retry = f.add('fixture.record', checks, dict(
        fixtures_record_binding(f), action='invalidate',
        rule='early-stop cleanup deletes any record at path again, so a stop after the lease with the first '
             'invalidation incomplete never leaves the previous record usable; a no-op when no record exists',
        on_failure='keep the lease: the release below needs a completed invalidation'),
        on_stop=True, on_stop_requires=dict(requires or {}, started_any=[]))
    return [first['id'], retry['id']]


def on_stop_plan(flow, completed, lease_owned=True, started=(), failed=(), results=None):
    done = {s['id'] for s in flow['steps'] if s['id'] in set(completed)}
    failed = set(failed) - done
    results = results or {}
    acquired = any(s['id'] in done and s['op'] == 'rig.lease' and s['args'].get('action') == 'acquire'
                   for s in flow['steps'])
    held = acquired and lease_owned
    begun = done | set(started)
    ops = {s['op'] for s in flow['steps'] if s['id'] in begun and not s.get('on_stop')}
    captured = {s['op'] for s in flow['steps'] if s['id'] in done and not s.get('on_stop')}
    plan = []
    for s in flow['steps']:
        if not s.get('on_stop') or s['id'] in done or s['id'] in failed:
            continue
        requires = s.get('on_stop_requires', {})
        if 'lease' in requires and not held:
            continue
        need = requires.get('started_any')
        snapshot = requires.get('snapshot')
        if snapshot and snapshot not in captured:
            continue
        after = requires.get('completed_any')
        if after and not set(after) & done:
            continue
        if not need or ops & set(need):
            plan.append(s['id'])
            if results.get(s['id'], True):
                done.add(s['id'])
    return plan


SEGMENT_RECORD = ('segment records: id, complete (its until condition met, not aborted), valid (autosave off, no save '
                  'and an unchanged save epoch inside it, receipts pass) and invalid_reasons')
ALIGNMENT_SEGMENTS = ('G3.alignment',)
ALIGNMENT_RECORD = ("alignment segments also carry presentation: host.attribute's F4c presentation block for the segment "
                    '(established, aligned, joined_fraction); the segment is complete only when the join is established '
                    'at joined_fraction >= 0.99')


def box_side(chunk_id, groups, segments=(), alignment=()):
    if not groups:
        return []
    steps = []
    args = dict(chunk=chunk_id, segments=list(segments), record=SEGMENT_RECORD, out=f'report-{chunk_id}.json',
                key='segments', rule='adds the key only; rows, windows and overall stay as analyze.py wrote them')
    if alignment:
        args.update(alignment_segments=list(alignment), alignment_record=ALIGNMENT_RECORD,
                    inputs=['host.attribute presentation blocks'])
    record = [('host.segments', args)]
    for op, args in (
            ('host.assemble_export', dict(chunk=chunk_id, groups=groups, format='perf-gate-export/v1',
                                          out=f'export-{chunk_id}.json', require_header=OBSERVED_FIELDS,
                                          inputs=['run_header', 'window labels', 'probe pages', 'trace CSV',
                                                  'measurements (S5, L1-L4, R1)'])),
            ('host.attribute', dict(chunk=chunk_id, command='F4c attribute.py over presented and whole-frame '
                                                            'intervals >= 50 ms',
                                    inputs=['probe pages', 'trace CSV', 'Player.log'])),
            ('host.analyze', dict(chunk=chunk_id, command=f'python tools/perf-gate/analyze.py export-{chunk_id}.json '
                                                          f'--json-out report-{chunk_id}.json '
                                                          f'--md-out report-{chunk_id}.md')),
            *(record if segments else [])):
        steps.append(dict(id=f'B{len(steps) + 1:03d}', op=op, checks=['G11'], args=args,
                          capabilities=capabilities_of(op)))
    return steps


def chunk_estimate_real_seconds(f):
    pace = f.fixtures['declared_pace']
    declared = pace['game_clock_factor']
    total = estimate_real_seconds(f)
    speed, clock, first_step = {}, {}, {}
    for s in f.steps:
        p, args = s['process'], s['args']
        if s['window'] is not None and s['window'] not in first_step:
            first_step[s['window']] = speed.get(p, 1)
        if s['op'] == 'ft.time' and 'speed' in args:
            speed[p] = args['speed']
            if s['window'] is not None:
                first_step[s['window']] = args['speed']
        if s['op'] == 'ft.load':
            save = args['save']
            clock[p] = (minute_of(PREP_AT.split()[-1]) if save.endswith('@prep') else
                        minute_of(save[-4:-2] + ':' + save[-2:]) if re.search(r'@d3-\d{4}$', save) else None)
        if s['op'] == 'ft.time' and 'advance_to' in args:
            target = minute_of(args['advance_to'].split()[-1])
            if clock.get(p) is not None and target > clock[p]:
                factor = f.load_factor.get(p, declared)
                total += (target - clock[p]) * pace['real_seconds_per_game_minute'] * declared / factor / args['speed']
            clock[p] = target
        if s['op'] == 'fixture.anchors':
            total += args['survey_game_minutes'] * pace['real_seconds_per_game_minute'] / speed.get(p, 1)
    skips = {s['window'] for s in f.steps if s['op'] == 'time_machine.skip'}
    for w in f.windows:
        if w['kind'] != 'segment':
            continue
        until = w['until']
        if w['id'] in skips:
            total += SKIP_REAL_SECONDS
        elif 'real_seconds_at_least' in until:
            total += until['real_seconds_at_least']
        elif 'clean_real_seconds_at_least' in until:
            total += until['clean_real_seconds_at_least']
        else:
            factor = f.load_factor.get(w['process'], declared)
            total += (until['game_minutes_since_start_at_least'] * pace['real_seconds_per_game_minute'] * declared
                      / factor / first_step.get(w['id'], 1))
    return round(total)


def chunk_effective(f):
    rows = []
    for info in f.process_info.values():
        if info['build'] == 'candidate' and info['pc_config'] not in rows:
            rows.append(info['pc_config'])
    settings = sorted({info['settings'] for info in f.process_info.values()}) or ['primary']
    if len(rows) > 1 or len(settings) > 1:
        raise FlowError(f'chunk {f.chunk} mixes PC config rows {rows} or settings {settings}; one chunk header holds one '
                        'of each')
    return (rows[0] if rows else dict(f.fixtures['pc_config_defaults'])), settings[0]


def _check_declared(fixtures, contract):
    rows = fixtures['pc_config_defaults']
    wrong = {k: rows.get(k) for k, v in contract['declared_crowd'].items() if rows.get(k) != v}
    if wrong:
        raise FlowError(f"pc_config_defaults {wrong} differ from the contract's declared crowd {contract['declared_crowd']}")
    if rows.get('GameClockFactor') != fixtures['declared_pace']['game_clock_factor']:
        raise FlowError('pc_config_defaults GameClockFactor differs from declared_pace.game_clock_factor')
    if rows.get('PhysicalEnabled') is not True:
        raise FlowError('pc_config_defaults must enable physical bodies')


def _body_flow(fixtures, scripts, contract, chunk_id, body):
    f = Flow(fixtures, scripts, contract)
    f.chunk = chunk_id
    body(f)
    if f.process is not None:
        f.end_process(['restore'])
    return f


def _g14_one_process(f):
    soak = [w for w in f.windows if w['kind'] == 'window' and 'G14' in w['checks']]
    days = next(r['soak_game_days'] for r in f.contract['rows'] if r['id'] == 'R1')
    if len(soak) != days or len({w['process'] for w in soak}) != 1:
        raise FlowError(G14_ONE_SESSION)


def build_chunk_flow(fixtures, scripts, contract, inputs_sha256, chunk_id, movement_state=None, run_id=None,
                     enforce_target=True):
    fixtures = _with_run_id(fixtures, run_id)
    bodies = dict(chunk_bodies(fixtures))
    if chunk_id not in bodies:
        if chunk_id.startswith('G14'):
            raise FlowError(f'{chunk_id!r} refused: {G14_ONE_SESSION}')
        raise FlowError(f'unknown chunk {chunk_id!r}; --list-chunks lists the chunk ids')
    _check_declared(fixtures, contract)
    if chunk_id == 'G11':
        return g11_flow(fixtures, scripts, contract, inputs_sha256)
    body = bodies[chunk_id] or prepare_fixtures
    fixtures_chunk = chunk_id == 'fixtures'
    scratch = _body_flow(fixtures, scripts, contract, chunk_id, body)
    checkpoints = [] if fixtures_chunk else sorted({s['args']['source'] for s in scratch.steps
                                                    if s['op'] == 'fixture.copy'})
    f = Flow(fixtures, scripts, contract)
    f.chunk = chunk_id
    f.run = run_id or f.run
    g1_lite(f, movement_state, checkpoints, fixtures_chunk, chunk_effective(scratch)[1])
    if not fixtures_chunk:
        header_require(f, ['G1-lite'])
    f.g1_lite_bodies = not fixtures_chunk
    body(f)
    if f.process is not None:
        f.end_process(['restore'])
    if fixtures_chunk:
        header_require(f, ['G1-lite'])
    if chunk_id == 'G14':
        _g14_one_process(f)
    chunk_restore(f, chunk_id, publish=fixtures_chunk and bool(existing_of(fixtures)))
    seconds = chunk_estimate_real_seconds(f)
    minutes = round(seconds / 60, 1)
    long_reason = CHUNK_LONG.get(chunk_id)
    if enforce_target and minutes > CHUNK_MAX_MINUTES and not long_reason:
        raise FlowError(f'chunk {chunk_id} is estimated at {minutes} real minutes, over the {CHUNK_MAX_MINUTES} min '
                        f'target; split it')
    first_verify = next((s['id'] for s in f.steps if s['op'] in ('fixture.record_verify', 'fixture.hash')), None)
    fallback = {('ft.console', 'pc population manifest'): first_verify, ('fixture.shops', None): first_verify,
                ('fixture.hash', None): first_verify, ('probe.page', None): None,
                ('ft.state', 'pc_config'): None, ('script.run', 'S-path'): None}
    existing = fixtures['fixtures']['FT-F4-Declared'].get('existing')
    if existing:
        fallback[('fixture.hash', existing['ft_save'])] = first_verify
    header = run_header(f, movement_state, fallback)
    pc_config, settings = chunk_effective(f)
    header['pc_config'].update(value=pc_config, filled_by=None,
                               verified_by=[s['id'] for s in f.steps if s['op'] == 'ft.state'
                                            and 'pc_config' in json.dumps(s['args'])],
                               note="this chunk's effective candidate rows: the declared defaults with the chunk's "
                                    'declared overrides (G9 runs GameClockFactor 1); every candidate launch applies and '
                                    'reads them back; the rollup checks them per chunk')
    header['settings_read_back'].update(settings=settings, declared=fixtures['declared_settings'][settings],
                                        verified_by=[s['id'] for s in f.steps
                                                     if s['op'] == 'settings.apply_readback' and s['process']],
                                        note="this chunk's settings, applied to the isolated profile and read back in "
                                             'G1-lite before header.require (the High-preset arm reads back High); '
                                             'every launch applies and reads them back again with focus; the rollup '
                                             'checks them per chunk')
    header['rig_capabilities'].update(used=sorted(capability_table(fixtures)),
                                      chunk_uses=header['rig_capabilities']['used'],
                                      note='the versioned host capability inventory, the same list in every chunk; '
                                           'chunk_uses names the ones this chunk exercises')
    if not fixtures_chunk:
        header['fixtures'].update(filled_by=None, source="the fixtures chunk's provenance record (every fixture and "
                                                         'checkpoint hash), the same in every chunk',
                                  verified_by=[s['id'] for s in f.steps
                                               if s['op'] in ('fixture.record_verify', 'fixture.hash')],
                                  note='G1-lite verifies the checkpoints this chunk loads against that record')
    for field in RECORD_FIELDS:
        if not fixtures_chunk:
            header[field]['note'] = "from the fixtures chunk's record, carried with the verified checkpoint hashes"
            if existing:
                header[field]['record_field'] = f'header_fields.{field}'
    body_load = header['observed_body_load']
    if body_load['filled_by'] is None:
        script_run = next((s['id'] for s in f.steps if s['op'] == 'script.run'), None)
        physical = next((s['id'] for s in f.steps if s['op'] == 'log.physical_diagnostics'), None)
        if script_run or physical:
            body_load['filled_by'] = script_run or physical
        else:
            body_load['value'] = 'n/a'
            body_load['note'] = 'this chunk exports no window'
    groups = sorted({w['export_group'] for w in f.windows})
    order = ['G1-lite'] + [c for c in CHECK_ORDER if c not in ('G1', 'cleanup')] + ['restore']
    present = {c for s in f.steps for c in s['checks']}
    pending_index = {}
    for s in f.steps:
        for n in s['capabilities'][PENDING]:
            pending_index.setdefault(n, []).append(s['id'])
    checks = sorted({c for s in f.steps for c in s['checks']} - {'G1-lite', 'restore', 'fixtures'},
                    key=CHECK_ORDER.index) or ['fixtures']
    report = f'report-{chunk_id}.json' if groups else None
    gate = [w for w in f.windows if w['kind'] == 'window']
    out = {
        'format': FORMAT,
        'plan': 'docs/plans/f4-perf-gate.md, Decisions 1, 2, 3 and 8; section 7; Chunked execution',
        'contract_version': contract['contract'],
        'inputs_sha256': inputs_sha256,
        'runs_nothing': 'This file is a flow description. The batched rig executes it; the generator does not.',
        'chunk': dict(id=chunk_id, checks=checks, estimated_minutes=minutes, target=CHUNK_TARGET,
                      over_target=minutes > CHUNK_MAX_MINUTES, long=long_reason, pc_lock=True,
                      required=report is not None and not (gate and all(w['labels']['arm'] != 'primary' for w in gate)),
                      pc_config=pc_config, settings_read_back=fixtures['declared_settings'][settings],
                      report=report, depends_on=[] if fixtures_chunk else ['fixtures'],
                      checkpoints=checkpoints, export_groups=groups),
        'rules': dict(min_clean_real_seconds=f.min_clean, warmup_real_seconds=f.warmup,
                      window_game_span_minutes=f.span, window_planned_real_seconds=f.planned,
                      window_abort_after_real_seconds=f.abort_after, checkpoint_lead_game_minutes=f.lead,
                      order='ABAB per condition: repetition r runs reference then candidate',
                      first_window_per_process='discarded prime window',
                      matched_stop='matched windows stop at the game span only; a window below the clean floor is short',
                      on_stop=ON_STOP_RULE + (ON_STOP_RECORD_RULE if any(
                          'completed_any' in s.get('on_stop_requires', {}) for s in f.steps) else ''),
                      autosave="recorded and disabled in this chunk's G1-lite; verified off after every launch and load "
                               "and before every window; restored at the end of the chunk",
                      saves='only in the fixtures chunk, outside windows; the reference arm never saves',
                      g1_lite='identity, hashes, profile, tracer and checkpoint hashes before any launch; the declared '
                              'crowd and clock factor are checked when the flow is generated, read back at every '
                              'candidate launch and, with physical bodies, after the first candidate load',
                      independence='the chunk restores the rig at its end and shares only the fixtures chunk '
                                   'checkpoints on disk, verified by hash in G1-lite; no in-process state crosses chunks',
                      estimate='declared unheld pace; counts load, warm-up, prime, gate windows, segments and '
                               'checkpoint advances',
                      rollup=ROLLUP_REPORTS_RULE,
                      excluded=dict(G12='not requested for the chunked gate', G15='deferred (Decision 2)')),
        'capabilities': capability_table(f.fixtures),
        'run_header': header,
        'checks': check_summary(f, [c for c in order if c in present]),
        'pending_capabilities': pending_summary(f, pending_index),
        'processes': [dict(process=p, **i) for p, i in sorted(f.process_info.items())],
        'windows': f.windows,
        'estimated_real_seconds': seconds,
        'steps': f.steps,
        'box_side': box_side(chunk_id, groups, [w['id'] for w in f.windows if w['kind'] == 'segment'],
                             [w['id'] for w in f.windows if w['id'] in ALIGNMENT_SEGMENTS]),
    }
    car = next((s for s in f.steps if s['op'] == 'fixture.car' and s.get('optional')), None)
    if car:
        out['chunk']['records'] = dict(owned_car=car['record'])
    return out


def g11_flow(fixtures, scripts, contract, inputs_sha256):
    reports = [c['report'] for c in chunk_catalogue(fixtures, scripts, contract, inputs_sha256) if c['report']]
    command = 'python tools/perf-gate/report.py --rollup-dir . --json-out rollup.json --md-out rollup.md'
    step = dict(id='0001', op='host.rollup', checks=['G11'], process=None, build=None, window=None,
                args=dict(command=command, inputs=reports, reads='the inputs present in the directory; other files there, such as an earlier rollup, are not read',
                          rule='report.py --rollup-dir: union of the chunk reports present; the chunk catalogue names '
                               'the expected ones, so absent reports stay not run and optional ones never block'),
                capabilities=capabilities_of('host.rollup'))
    return {
        'format': FORMAT,
        'plan': 'docs/plans/f4-perf-gate.md, section 7 check G11; Chunked execution',
        'contract_version': contract['contract'],
        'inputs_sha256': inputs_sha256,
        'runs_nothing': 'This file is a flow description. The box runs it after the chunk reports are in.',
        'chunk': dict(id='G11', checks=['G11'], estimated_minutes=0, target=CHUNK_TARGET, over_target=False,
                      long=None, pc_lock=False, required=False, report=None, depends_on=reports, checkpoints=[],
                      export_groups=[]),
        'rules': dict(rollup=ROLLUP_REPORTS_RULE, pc='box-side only: no rig lease, no game process'),
        'processes': [], 'windows': [], 'estimated_real_seconds': 0, 'steps': [step], 'box_side': [],
    }


def chunk_catalogue(fixtures, scripts, contract, inputs_sha256, enforce_target=False):
    out = []
    for chunk_id, _ in chunk_bodies(fixtures):
        if chunk_id == 'G11':
            out.append(dict(id='G11', checks=['G11'], estimated_minutes=0, pc_lock=False, required=False, long=None,
                            over_target=False, report=None, windows=[], pc_config=None, settings_read_back=None))
            continue
        flow = build_chunk_flow(fixtures, scripts, contract, inputs_sha256, chunk_id, enforce_target=enforce_target)
        ch = flow['chunk']
        windows = [dict(id=w['id'], kind=w['kind'], build=w['build'], process=w['process'],
                        arm=w.get('labels', {}).get('arm'), script=w.get('script'),
                        condition=w.get('labels', {}).get('condition'),
                        repetition=w.get('labels', {}).get('repetition'), alignment=w['id'] in ALIGNMENT_SEGMENTS)
                   for w in flow['windows']]
        out.append(dict(id=chunk_id, checks=ch['checks'], estimated_minutes=ch['estimated_minutes'], pc_lock=True,
                        required=ch['required'], long=ch['long'], over_target=ch['over_target'],
                        report=ch['report'], windows=windows, pc_config=ch['pc_config'],
                        settings_read_back=ch['settings_read_back']))
    return out


DROPPED_NOTE = "W-idle dropped from the gate by Peter's decision of 2026-11-29 (docs/plans/f4-perf-gate.md, Windows)"


def list_chunks(catalogue):
    lines = [f"{'chunk':<32} {'minutes':>7}  {'lock':<4}  {'checks':<16} note"]
    for c in catalogue:
        note = []
        if c['long']:
            note.append('longer than the 60-70 min target: ' + c['long'])
        elif c['over_target']:
            note.append(f'REFUSED: over the {CHUNK_MAX_MINUTES} min target')
        if not c['pc_lock']:
            note.append('box-side rollup, no rig lease')
        elif not c['report']:
            note.append('produces the checkpoints every other chunk loads; run first')
        elif not c['required']:
            note.append('report-only arm, outside the overall verdict')
        lines.append(f"{c['id']:<32} {c['estimated_minutes']:>7.1f}  {'PC' if c['pc_lock'] else 'box':<4}  "
                     f"{','.join(c['checks']):<16} {'; '.join(note)}".rstrip())
    pc = [c['estimated_minutes'] for c in catalogue if c['pc_lock']]
    required = sum(1 for c in catalogue if c['pc_lock'] and c['report'] and c['required'])
    lines.append(f'{len(pc)} PC chunks ({required} required reports), {sum(pc) / 60:.1f} real hours in total; '
                 'G12 not requested; G15 deferred')
    lines.append(DROPPED_NOTE)
    return '\n'.join(lines) + '\n'


def chunk_markdown(flow):
    ch = flow['chunk']
    lines = [f"# Perf gate chunk {ch['id']} ({flow['format']})", '',
             f"Checks {', '.join(ch['checks'])}. Estimated {ch['estimated_minutes']} real minutes"
             + (f"; longer than the 60-70 min target: {ch['long']}" if ch['long'] else '') + '. '
             + ('Holds its own rig lease, starts with G1-lite and ends with the restore steps.' if ch['pc_lock']
                else 'Box-side only, no rig lease.')
             + (f" Report `{ch['report']}`." if ch['report'] else ''), '']
    if not ch['pc_lock']:
        lines += ['| Step | Op | Command |', '| --- | --- | --- |']
        lines += [f"| {s['id']} | {s['op']} | `{s['args']['command']}` |" for s in flow['steps']]
        return '\n'.join(lines) + '\n'
    return '\n'.join(lines) + '\n' + markdown(flow).split('\n', 2)[2]


def markdown(flow):
    lines = [f"# Perf gate flow ({flow['format']})", '',
             f"Contract `{flow['contract_version']}`. Inputs SHA-256 `{flow['inputs_sha256'][:16]}`. "
             f"{len(flow['steps'])} steps, {len(flow['processes'])} processes, "
             f"{sum(1 for w in flow['windows'] if w['kind'] == 'window')} gate windows, "
             f"{sum(1 for w in flow['windows'] if w['kind'] == 'prime')} discarded prime windows, "
             f"{sum(1 for w in flow['windows'] if w['kind'] == 'segment')} segments. "
             f"Estimated {flow['estimated_real_seconds'] / 3600:.1f} real hours.", '',
             '| Check | Steps | Windows | Pending capabilities | Pending via fixture |', '| --- | --- | --- | --- | --- |']
    for check, s in flow['checks'].items():
        lines.append(f"| {check} | {s['steps']} | {s['windows']} | {', '.join(s['pending']) or '-'} | "
                     f"{', '.join(s['pending_via_fixture']) or '-'} |")
    lines += ['', '| Header field | Filled by step |', '| --- | --- |']
    for field, spec in flow['run_header'].items():
        lines.append(f"| {field} | {spec['filled_by'] or 'constant ' + str(spec['value'])} |")
    return '\n'.join(lines) + '\n'


def main(argv=None):
    parser = argparse.ArgumentParser(description=f'Generate the F4 perf-gate rig flow ({FORMAT}) from fixtures.json, '
                                                 f'scripts/ and {DEFAULT_CONTRACT.name}.')
    parser.add_argument('--out', type=Path)
    parser.add_argument('--md-out', type=Path)
    parser.add_argument('--chunk', help='emit one self-contained chunk flow (an independent PC session); '
                                        'see --list-chunks')
    parser.add_argument('--list-chunks', action='store_true', help='list chunk ids with their estimated real minutes')
    parser.add_argument('--movement-state', help='header movement label, for example movement=pre-F2d; '
                                                 'default: filled by the batch from the candidate commit')
    parser.add_argument('--run-id', help='batch run id substituted for ${run} in producer save names; '
                                         'default: left as ${run} for the batch to fill')
    parser.add_argument('--fixtures', type=Path, default=DEFAULT_FIXTURES)
    parser.add_argument('--scripts', type=Path, default=DEFAULT_SCRIPTS)
    parser.add_argument('--contract', type=Path, default=DEFAULT_CONTRACT)
    args = parser.parse_args(argv)
    if not args.list_chunks and args.out is None:
        parser.error('--out is required unless --list-chunks is given')
    try:
        inputs = load_inputs(args.fixtures, args.scripts, args.contract)
        if args.list_chunks:
            catalogue = chunk_catalogue(*inputs)
            sys.stdout.write(list_chunks(catalogue))
            return 2 if any(c['over_target'] and not c['long'] for c in catalogue) else 0
        if args.chunk:
            flow = build_chunk_flow(*inputs, args.chunk, movement_state=args.movement_state, run_id=args.run_id)
        else:
            flow = build_flow(*inputs, movement_state=args.movement_state, run_id=args.run_id)
    except FlowError as e:
        print(f'REFUSED: {e}', file=sys.stderr)
        return 2
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(flow, indent=1, sort_keys=True) + '\n', encoding='utf-8')
    if args.md_out:
        args.md_out.write_text(chunk_markdown(flow) if args.chunk else markdown(flow), encoding='utf-8')
    return 0


if __name__ == '__main__':
    sys.exit(main())
