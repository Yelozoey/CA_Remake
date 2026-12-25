"""Summarize clock probes from local Windows processes. Never compare QPC across hosts."""
import argparse
import csv
import re
import sys
from pathlib import Path

LINE = re.compile(r'^\[CA Timing\] (\w+) (.*)')
PAIR = re.compile(r'(\w+)=([^\s]+)')


def records(file):
    for line in file.read_text(encoding='utf-8-sig', errors='replace').splitlines():
        m = LINE.match(line)
        if m:
            yield m[1], dict(PAIR.findall(m[2]))


def timeline(folder):
    folder = Path(folder)
    player = folder / 'player.log'
    if not player.is_file():
        player = folder / 'actor.log'
    logs = (list(records(player)), list(records(folder / 'server.log')))
    freq = [int(next(row['frequency'] for tag, row in data if tag == 'clock')) for data in logs]
    if freq[0] != freq[1] or freq[0] < 1:
        raise ValueError('Mismatched QPC frequencies')
    ticks = freq[0] / 1000.0
    client_mode = next(row.get('mode', 'probe') for tag, row in logs[0] if tag == 'clock')
    table = {}
    shots = {}
    current = None
    for entries in logs:
        for tag, row in entries:
            if tag in {'receive', 'publish'}:
                table[tag, row['target'], row['tick']] = int(row['clock'])
            elif tag == 'view':
                current = row
            elif tag in {'submit', 'preview', 'marker', 'execute'}:
                rec = shots.setdefault(int(row['shot']), {})
                rec[tag] = row
                if tag in {'submit', 'preview'} and current:
                    rec['view'] = current
                    current = None
    for request, rec in sorted(shots.items()):
        if 'view' not in rec:
            continue
        if 'execute' not in rec:
            raise ValueError(f'Missing execution of {request} in {folder}')
        view = rec['view']
        execute = rec['execute']
        start = int(rec.get('preview', rec['submit'])['clock'])
        marker = rec.get('marker', {})
        valid = marker.get('tick') == execute['admitTick']
        at = int((marker if valid else execute)['clock'])
        finish = int(execute['clock'])
        screen = int(view['clock'])
        weight = int(view['blend']) / 65535
        # Both endpoint timestamps are measured, interpolation is only for the time decomposition.
        def blend(tag):
            a = table[tag, view['target'], view['earlier']]
            b = table[tag, view['target'], view['later']]
            return a + weight * (b - a)
        base = blend('publish')
        local = blend('receive')
        def ms(x, y):
            return round((y - x) / ticks, 2)
        yield dict(request=request, mode=view.get('mode', client_mode), bufferTicks=view.get('delay', ''),
                   jitterMs=view.get('jitter',''), rttMs=view.get('rtt',''), marker=int(valid),
                   toClientMs=ms(base, local), displayBufferMs=ms(local, screen), inputFrameMs=ms(screen, start),
                   toAdmissionMs=ms(start, at), viewAgeMs=ms(base, at), postAdmissionMs=ms(at, finish))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path)
    args = parser.parse_args()
    rows = list(timeline(args.folder))
    if not rows:
        parser.error('No matched view, input and server samples')
    out = csv.DictWriter(sys.stdout, fieldnames=rows[0], lineterminator='\n')
    out.writeheader()
    out.writerows(rows)


if __name__ == '__main__':
    main()
