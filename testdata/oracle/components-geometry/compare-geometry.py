"""Compares the boxes of every element of a component page, in Chrome and in our engine, in document order.

  compare-geometry.py <chrome trace log (.log.json)> <our trace log> [--tolerance 0.5] [--top 15]

Prints the first elements whose rectangle differs by more than the tolerance (the cause of a shift is usually the first one) and the count.
"""
import json, sys
args = [a for a in sys.argv[1:] if not a.startswith('--')]
tol = float(sys.argv[sys.argv.index('--tolerance') + 1]) if '--tolerance' in sys.argv else 0.5
top = int(sys.argv[sys.argv.index('--top') + 1]) if '--top' in sys.argv else 15
def boxes(path):
    for e in json.load(open(path))['entries']:
        if e.get('label') == 'geometry':
            return e['value']
a, b = boxes(args[0]), boxes(args[1])
print('scrollHeight chrome', a['scrollHeight'], 'ours', b['scrollHeight'])
bm = {x[0]: x[1:] for x in b['boxes']}
shown = bad = missing = 0
for x in a['boxes']:
    o = bm.get(x[0])
    if o is None:
        missing += 1
        continue
    if any(abs(p - q) > tol for p, q in zip(x[1:], o)):
        bad += 1
        if shown < top:
            shown += 1
            print('DIFF', x[0], 'chrome', x[1:], 'ours', o)
print('elements chrome', len(a['boxes']), 'ours', len(b['boxes']), 'only in chrome', missing, 'differing', bad)
