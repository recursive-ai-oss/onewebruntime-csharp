"""Compares Chrome's trace log with the sample tour's output, step by step.

  compare-facts.py <chrome trace log (.log.json)> <tour output (label: json per line)>

Every eval step of the trace that has the label of a tour step is compared member by member; prints each difference and the count.
"""
import json, sys
chrome = json.load(open(sys.argv[1]))
ours = {}
for line in open(sys.argv[2]):
    if ': {' in line:
        k, v = line.split(': ', 1)
        ours[k] = json.loads(v)
entries = [e for e in chrome['entries'] if e.get('op') == 'eval' and e.get('label') in ours]
bad = 0
def diff(a, b, path=''):
    global bad
    if isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a) | set(b)):
            diff(a.get(k), b.get(k), path + '.' + k)
    elif a != b:
        bad += 1
        print('  DIFF', path, 'chrome=', json.dumps(a), 'ours=', json.dumps(b))
for e in entries:
    print('==', e['label'])
    diff(e.get('value'), ours[e['label']])
print('steps compared:', len(entries), 'of', len(ours), 'divergences:', bad)
