#!/usr/bin/env python3
"""Зведення CSV експериментів (ExperimentRecorder) у числа для таблиць 4.2 і 4.3 записки.

Використання: python3 scripts/experiment_summary.py <файли або каталоги з experiment-*.csv>...
Метрики: середні по секундах для кожної групи (режим, кількість активних учасників, роль).
Failover: лише kind=failover з виміряним total_ms.
"""
import csv
import statistics
import sys
from collections import defaultdict
from pathlib import Path


def files(args):
    for a in args:
        p = Path(a)
        yield from (sorted(p.rglob('experiment-*.csv')) if p.is_dir() else [p])


def num(v):
    try:
        return float(v)
    except (TypeError, ValueError):
        return None


def mean(xs):
    xs = [x for x in xs if x is not None]
    return statistics.mean(xs) if xs else None


def fmt(v, digits=1):
    return '—' if v is None else f'{v:.{digits}f}'


def main(args):
    per_second = defaultdict(list)  # (node, time) -> рядки-з'єднання
    failovers = []
    for f in files(args):
        with open(f, newline='', encoding='utf-8') as fh:
            rows = list(csv.DictReader(fh))
        if f.name.endswith('-metrics.csv'):
            for r in rows:
                per_second[(f, r['node'], r['time_utc'])].append(r)
        elif f.name.endswith('-failover.csv'):
            failovers += [r for r in rows if r['kind'] == 'failover']

    groups = defaultdict(list)
    for links in per_second.values():
        r0 = links[0]
        pairs = {('relay' if 'Relay' in (l['local_candidate'], l['remote_candidate'])
                  else 'srflx' if {'Srflx', 'Prflx'} & {l['local_candidate'], l['remote_candidate']}
                  else 'host') for l in links}
        groups[(r0['mode'], r0['active_participants'], r0['role'])].append({
            'out': sum(num(l['out_kbps']) or 0 for l in links),
            'in': sum(num(l['in_kbps']) or 0 for l in links),
            'rtt': mean(num(l['rtt_ms']) for l in links),
            'jitter': mean(num(l['jitter_ms']) for l in links),
            'loss': mean(num(l['loss_fraction']) for l in links),
            'cpu': num(r0['cpu_percent']),
            'pairs': pairs,
            'node': r0['name'],
        })

    print('== Метрики (середнє по секундах; out/in — сума по всіх медіаз\'єднаннях вузла)')
    print('mode      N  role         samples nodes  out_kbps  in_kbps  rtt_ms  jitter_ms  loss_%  cpu_%  pairs')
    for (mode, n, role), xs in sorted(groups.items()):
        pairs = defaultdict(int)
        for x in xs:
            for p in x['pairs']:
                pairs[p] += 1
        loss = mean(x['loss'] for x in xs)
        print(f"{mode:9} {n:>2} {role:12} {len(xs):>7} {len({x['node'] for x in xs}):>5} "
              f"{fmt(mean(x['out'] for x in xs), 0):>9} {fmt(mean(x['in'] for x in xs), 0):>8} "
              f"{fmt(mean(x['rtt'] for x in xs)):>7} {fmt(mean(x['jitter'] for x in xs)):>10} "
              f"{fmt(None if loss is None else loss * 100, 2):>7} {fmt(mean(x['cpu'] for x in xs), 0):>6}  "
              + ' '.join(f'{k}:{v}' for k, v in sorted(pairs.items())))

    print()
    totals = [num(r['total_ms']) for r in failovers if num(r['total_ms']) is not None]
    media = [num(r['state_to_media_ms']) for r in failovers if num(r['state_to_media_ms']) is not None]
    detect = [num(r['heartbeat_to_detect_ms']) for r in failovers if num(r['heartbeat_to_detect_ms']) is not None]
    print(f'== Failover: вимірювань (вузол × подія) = {len(totals)}, подій = {len({r["epoch"] + r["new_relay"] for r in failovers})}')
    if totals:
        print(f'total, мс: min {min(totals):.0f}  mean {statistics.mean(totals):.0f}  max {max(totals):.0f}  '
              f'≤3000 мс: {100 * sum(t <= 3000 for t in totals) / len(totals):.0f} %')
    if detect:
        print(f'last heartbeat → detect, мс: mean {statistics.mean(detect):.0f}')
    if media:
        print(f'state → first frame, мс: mean {statistics.mean(media):.0f}  max {max(media):.0f}')


if __name__ == '__main__':
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    main(sys.argv[1:])
