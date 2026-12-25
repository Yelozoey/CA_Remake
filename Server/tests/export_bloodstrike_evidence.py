"""Validate and collect local Windows test results. No network access or Unity dependency."""
from __future__ import annotations
import argparse
import csv
import hashlib
import json
import re
import shutil
import statistics as stats
from pathlib import Path
from analyze_bloodstrike_trace import timeline


def require(ok, why):
    if not ok:
        raise ValueError(why)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace")


def write(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")


def number(value):
    if value == 'True':
        return True
    if value == 'False':
        return False
    if re.fullmatch(r"-?\d+", value):
        return int(value)
    if re.fullmatch(r"-?\d+\.\d+", value):
        return float(value)
    return value


def values(line):
    return {key: number(value) for key, value in re.findall(r"([a-zA-Z]\w*)=([^\s,]+)", line)}


def csv_rows(file):
    with file.open(encoding='utf-8-sig', newline='') as f:
        return [{key: number(value) for key, value in row.items()} for row in csv.DictReader(f)]


def save_rows(file, rows):
    require(rows, f"Missing {file.name} data")
    file.parent.mkdir(parents=True, exist_ok=True)
    with file.open("w", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=rows[0])
        writer.writeheader()
        writer.writerows(rows)


def one(log, marker):
    lines = [row for row in log.splitlines() if marker in row]
    require(len(lines) == 1, f"Expected one '{marker}', got {len(lines)}")
    return values(lines[0])


def proof(file, text):
    # Trim engine boilerplate, local account names and absolute directory names.
    clean = [line for line in text.splitlines()
             if (line.startswith(('[CA ', 'PASS ', 'Core PASS', 'Replay PASS', 'Protocol rejection PASS',
                                  'Adaptive:', 'Raw:', 'Fixed:', 'full round PASS', 'Disconnect detected after',
                                  'Stress PASS', 'server:', 'player:', 'actor:', 'observer:')))
             and not re.search(r'[a-zA-Z]:[\\/]', line)]
    require(clean, f"No project records for {file}")
    write(file, "\n".join(clean) + "\n")


def benchmark(folder, out, name):
    archive = name == 'before' and not (folder / "samples.csv").is_file()
    samples = csv_rows(folder / ("before.csv" if archive else "samples.csv"))
    require(len(samples) >= 3, 'At least three independent benchmark runs are required')
    stored = []
    if archive:
        for line in read(folder / "before.log").splitlines():
            if line.startswith('[CA Bench] roundtrip PASS'):
                stored.append([])
            require(stored and line.startswith('[CA Bench] '), 'Invalid baseline log block')
            stored[-1].append(line)
        require(len(stored) == len(samples), 'Baseline logs do not match sample count')
    logs = []
    for index, row in enumerate(samples):
        require(row['n'] == 120 and row['ticks'] == 180 and row['allocValid'] == 1, 'Bad sampling scope')
        require(5.8 < row['seconds'] < 6.2 and row['travel'] > 3, 'Movement sample did not finish')
        log = '\n'.join(stored[index]) if archive else read(folder / row['sample'] / 'client.log')
        logs.extend(line for line in log.splitlines() if line.startswith('[CA Bench]'))
        for marker, fields in (('view', ('n','instances','meshes','allocEvents','usP50','usP95')),
                               ('wire', ('ticks','txBytes','rxBytes','seconds','travel')),
                               ('codec', ('idle','move','analog','action'))):
            actual = one(log, '[CA Bench] '+marker+' ')
            require(all(actual[k] == row[k] for k in fields), 'Sample and log disagree in '+marker)
        if name == 'before':
            require(row['instances'] == 120 and row['meshes'] == 120 and row['move'] == 31, 'Unexpected baseline')
        if name == "after":
            require(one(log, '[CA Bench] roundtrip PASS')['records'] == 2153, 'Missing mixed input round-trip')
            require(row['instances'] == 2 and row['meshes'] == 2 and row['move'] == 6, 'Unexpected cache or payload')
    save_rows(out / f'{name}.csv', samples)
    proof(out / f'{name}.log', '\n'.join(logs))
    keys = ('usP50','usP95','instances','meshes','allocEvents','move','idle','analog','action','txBytes','rxBytes')
    return dict(n=len(samples), **{key: stats.median(row[key] for row in samples) for key in keys},
                times=[row['usP50'] for row in samples], sent=[row['txBytes'] for row in samples])


def read_case(case, out):
    sources = [p for p in case.iterdir() if p.is_dir() and p.name.startswith(('run-', 'stress-'))]
    require(len(sources) == 1, f'Expected one session in {case}')
    raw = sources[0]
    text = ''
    for p in sorted(raw.glob("*.log")):
        text += p.stem + ":\n" + read(p) + "\n"
    reduced = '\n'.join(line for line in text.splitlines() if not line.startswith(
        ('[CA Rules/1]', '[CA Timing] publish', '[CA Timing] receive', '[CA Weak] reconcile delta=')))
    proof(out / f'{case.name}.log', reduced)
    replay = case / 'replay.txt'
    result = {}
    if replay.exists():
        result = one(read(replay), 'Replay PASS')
        journal = read(case / 'rules.txt')
        require(len(journal.splitlines()) == result['rows'], f'Incomplete journal in {case.name}')
        write(out / 'rules' / f'{case.name}.log', journal)
    return raw, text, result


def matrix(folder, out, checks):
    samples, stresses, replayed, summary = {}, [], [], {}
    for check in checks:
        name = check['test']
        if name in ('core','bench'):
            continue
        raw, log, replay = read_case(folder / name, out)
        if replay:
            replayed.append(dict(test=name, **replay))
        m = re.fullmatch(r'(move|history)-(\d+)-(\d+)-(\d+)', name)
        if m:
            kind, delay, pct, run = m.groups()
            key = (int(delay), int(pct), int(run))
            row = samples.setdefault(key, dict(delayMs=key[0], loss=key[1], run=key[2]))
            require(log.count(f'socket simulation active oneWayMs={delay} lossPercent={pct}') == 3, name)
            if kind == 'move':
                owner = one(log, 'owner correction PASS')
                remote = one(log, 'remote interpolation PASS')
                require(abs(owner['applied'] - 1.25) < .02 and owner['residual'] < .2, name)
                row.update(owner)
                row.update(remote)
            else:
                shot = one(log, '[CA Rewind] shot=2 ')
                cover = one(log, '[CA Rewind] shot=1 ')
                expired = one(log, '[CA Rewind] shot=3 ')
                require(cover['result'] == 'Wall' and not expired['rewound'] and expired['targetHp'] == shot['targetHp'], name)
                require(shot['serverTimeKnown'] and not (shot['rewound'] and shot['viewAgeMs'] > 200.01), name)
                row.update({k:shot[k] for k in ('rewound','result','liveWouldHit','viewAgeMs','queueTicks','targetHp')})
                reason = one(log, '[CA History] request=2 ')
                row.update(decision=reason['decision'])
                require((reason['decision'] == 'Valid') == shot['rewound'], name)
                traces = list(timeline(raw))
                require(len(traces) == 1 and traces[0]['mode'] == 'Adaptive', name)
                row.update(marker=traces[0]['marker'])
        elif name == 'receipt-order':
            require('[CA Delivery] PASS' in log and 'ignored late=' in log, name)
            summary['delivery'] = one(log, '[CA Delivery] shots ')
            summary['deliveryActor'] = one(log,'[CA Stress] localFire=')
        elif name.startswith('stress-'):
            counts = one(log, '[CA Stress] localFire=')
            _, delay, loss = name.split('-')
            require(counts['localFire'] == counts['accepted'] == replay['accepted'] == 33 and
                    counts['ackFire'] == counts['ackDraw'] == 0, name)
            paths=one(log, '[CA Delivery] shots ')
            require(paths['early'] + paths['reliable'] == 33, 'Delivery evidence '+name)
            stresses.append(dict(delayMs=int(delay), loss=int(loss), **counts, deferred=replay['deferred'], **paths))
        elif name == 'ten-kill-outage':
            summary['match'] = one(read(folder / name / 'result.txt'), 'full round PASS')
            summary['outage'] = one(log, '[CA Outage] PASS')
        elif name == 'rewind':
            summary['strict'] = [one(log, f'[CA Rewind] shot={i} ') for i in range(1,4)]
            require(summary['strict'][1]['rewound'] and not summary['strict'][1]['liveWouldHit'], name)
            summary['regions'] = sum(values(line)['rays'] for line in log.splitlines()
                                     if '[CA Anatomy]' in line and 'PASS model=' in line)
        elif name == 'motion':
            require('[CA Protocol] rejected' in log and log.count('[CA Protocol] accepted') == 2, name)
        elif name == 'lifecycle':
            require('round lifecycle PASS' in log, name)
    rows = [samples[key] for key in sorted(samples)]
    require(len(rows) >= 4 and len(stresses) >= 3 and 'delivery' in summary, 'Run the complete network and combat suites.')
    require({(s['delayMs'],s['loss']) for s in stresses} == {(r['delayMs'],r['loss']) for r in rows},
            'Stress runs and network cases must cover the same profiles')
    require(all('residual' in row and 'rewound' in row for row in rows), 'Unpaired runs')
    save_rows(out / 'network.csv', rows)
    save_rows(out / 'stress.csv', stresses)
    save_rows(out / 'replay.csv', replayed)
    summary['profiles'] = []
    for delay, loss in sorted(set(k[:2] for k in samples)):
        subset = [r for r in rows if (r['delayMs'],r['loss']) == (delay,loss)]
        def median(key):
            return round(stats.median(r[key] for r in subset), 1)
        summary['profiles'].append(dict(delay=delay, loss=loss, n=len(subset), rtt=median("rttMs"),
            residual=max(r['residual'] for r in subset), gap=median("longestGapMs"), holds=sum(r['holdCount'] for r in subset),
            age=median('viewAgeMs'), rewinds=sum(r['rewound'] for r in subset),
            historyHits=sum(r['rewound'] and r['result']=='Hit' and not r['liveWouldHit'] for r in subset)))
    summary.update(stresses=stresses, replayCases=len(replayed), replayRows=sum(r['rows'] for r in replayed), rows=rows)
    return summary


def presentation(folder, out, name):
    server = read(folder / "server.log")
    player = read(folder / "player.log")
    proof(out / f'{name}-client.log', '\n'.join(x for x in player.splitlines() if not x.startswith('[CA Timing] receive')))
    proof(out / f'{name}-server.log', '\n'.join(x for x in server.splitlines() if not x.startswith('[CA Timing] publish')))
    index = csv_rows(folder / 'frames' / 'frame-index.csv')
    stat = one(player, '[CA Capture] ')
    require(len(index) == stat['frames'] and stat['backpressure'] == 0, f'Incomplete {name} recording')
    require(all(a['unityFrame'] < b['unityFrame'] and a['elapsedMs'] < b['elapsedMs'] for a,b in zip(index,index[1:])), 'Timestamp order')
    save_rows(out / f"{name}-index.csv", index)
    if name == "tour":
        end = one(player, '[CA Demo] tour complete')
        require(end['compare'] and 'serverLiveOnly=True' in player, 'Comparison tour failed')
        stages = one(player, '[CA Stage] frames=')
        motors = [values(line) for line in player.splitlines() if line.startswith('[CA Compare] motor response')]
        offsets = [values(line) for line in player.splitlines() if line.startswith('[CA Compare] correction smooth=')]
        decay = [values(line) for line in player.splitlines() if line.startswith('[CA Compare] decay smooth=')]
        require([x['prediction'] for x in motors]==[False, True], 'Both prediction samples required')
        require([x['smooth'] for x in offsets] == [False,True] and [x['smooth'] for x in decay] == [False,True],
                'Correction samples required')
        require(all(abs(x['logical']-.55)<.01 and x['residual']<.01 for x in offsets), 'Correction mismatch')
        require(offsets[0]['instantJump']>.50 and offsets[1]['instantJump']<.05 and decay[1]['finalOffset']<.01,
                'Camera did not settle')
        return dict(capture=stat, end=end, stages=stages, motors=motors, offsets=offsets, decay=decay,
                    shot=one(player,'[CA Demo] shot=2 '), compare=one(player, '[CA Compare] rawFrames='))
    events = csv_rows(folder / 'events.csv')
    require(events[0]['event'] == 'begin' and events[-1]['event'] == 'pass', 'Incomplete event stream')
    save_rows(out / "events.csv", events)
    records = one(player, '[CA Workshop] client=')
    require(records['client'] and records['network'] and records['combat'], 'Workshop test failed')
    require(events[-1]['clip']==30 and events[-1]['reserve']==57 and events[-1]['authorityFires']==0, 'Final inventory')
    index_events = [e for e in events if e['event'] != 'sample']
    def find(kind, request):
        return next(e for e in index_events if e['event']==kind and e['request']==request)
    shots=[]
    for trace in timeline(folder):
        i=trace['request']
        local = find('local_fire', i)
        command = find('submit', i)
        accepted = find('receipt', i)
        server_row = one(server, f'[CA History] request={i} ')
        commit = one(server, f'[CA Combat] server shot={i} ')
        require(commit['ammo'] == f"{accepted['clip']}/{accepted['reserve']}", 'Inconsistent HUD')
        require(accepted['clip'] == local['clip']-1 and local['ms'] <= command['ms'] <= accepted['ms'], 'Shot order')
        require(abs(accepted['ms'] - local['ms'] - accepted['receiptMs']) <= 2, 'Receipt timing')
        require(abs(trace['viewAgeMs'] - server_row['ageMs']) < 2, 'Cross-process timestamp discrepancy')
        require((server_row['ageMs'] <= 200.0) == (server_row['decision'] == 'Valid'), 'History cap')
        path = one(player, f'[CA Delivery] applied request={i} ')['path']
        shots.append(dict(**trace, path=path, age=server_row['ageMs'], decision=server_row['decision'], hp=commit['targetHp'],
                     clip=accepted['clip'], receipt=accepted['receiptMs'], at=local['ms'], sent=command['ms'], ack=accepted['ms']))
    require(len(shots)==3, 'Three matched actions needed')
    save_rows(out / "shot-timing.csv", shots)
    rules = [line for line in server.splitlines() if line.startswith('[CA Rules/1]')]
    write(out / 'rules' / 'workshop.log', '\n'.join(rules)+'\n')
    write(out / 'workshop.rows', f'{len(rules)}\n')
    return dict(capture=stat, result=records, events=events, shots=shots,
                lowLatency=one(player, '[CA Workshop] targetHz=')['vsync']==0, journal=len(rules))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for key in ('suite','control','main','tour','out','player','sources'):
        parser.add_argument('--'+key, type=Path, required=True)
    parser.add_argument('--boundary', type=Path)
    parser.add_argument('--slow', type=Path)
    args=parser.parse_args()
    folder,out=args.suite,args.out
    out.mkdir(exist_ok=True,parents=True)
    checks = csv_rows(folder / 'checks.csv')
    require(len({row["test"] for row in checks}) == len(checks), 'Duplicate check')
    require(all(row['status']=='PASS' for row in checks), 'A check failed')
    require({'core','bench','motion','combat','rewind','visual','timer','short-match','lifecycle','ten-kill-outage'}
            <= set(row['test'] for row in checks), 'Missing checks')
    save_rows(out/'checks.csv',checks)
    binary=digest(args.player/'BloodstrikeLocal_Data'/'Managed'/'Assembly-CSharp.dll')
    require(read(folder/'player.sha256').strip().lower()==binary, 'Player build mismatch')
    for run in (args.main,args.tour):
        tag=run / 'player.sha256'
        require(tag.is_file() and read(tag).strip().lower()==binary, 'Capture build mismatch')
    write(out/'player.sha256',binary+'  BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll\n')
    shutil.copyfile(args.sources, out/'source.sha256')
    proof(out/'core.log',read(folder/'core'/'result.txt'))
    core=read(out/'core.log')
    clocks = {line.split(':')[0]:values(line) for line in core.splitlines() if line.startswith(('Raw:', 'Fixed:', 'Adaptive:'))}
    base=benchmark(args.control,out,'before')
    result=benchmark(folder/'bench',out,'after')
    data=dict(binary=binary,tests=len(checks),core=one(core,'Core PASS')['tests'],clocks=clocks,
              before=base,after=result,network=matrix(folder,out,checks),
              workshop=presentation(args.main,out,'workshop'),tour=presentation(args.tour,out,'tour'))
    require(base['n'] == result['n'], 'Please provide the same number of pre/post benchmark samples')
    for key,run in (('boundary',args.boundary), ('slow',args.slow)):
        if run:
            server, client = read(run/'server.log'), read(run/'player.log')
            row = one(server, '[CA History] request=2 ')
            ack = next(r for r in csv_rows(run / "events.csv") if r['event']=='receipt' and r['request']==2)
            meta = next(t for t in timeline(run) if t['request']==2)
            proof(out / ('prior-'+key+'.log'), '\n'.join(line for line in (server + '\n'+client).splitlines() if line.startswith(
                 ('[CA History]','[CA Combat] server shot=','[CA Workshop] ','[CA Protocol] accepted'))))
            require((row['decision']=='Expired' and row['ageMs']>200) if key=='boundary'
                    else row['decision']=='Valid' and ack['receiptMs']>500, f'Not a valid example of {key}')
            data[key] = dict(**row, receipt=ack['receiptMs'], afterMs=meta['postAdmissionMs'])
    require(data['network']['regions'] == 396, 'Anatomy reference tests missing')
    write(out/'data.json',json.dumps(data,ensure_ascii=False,allow_nan=False,indent=2)+'\n')
    print(f"Evidence PASS cases={len(checks)} replay={data['network']['replayRows']} runs={len(data['network']['rows'])}")


if __name__ == '__main__':
    main()
