import json, sys
# compare-facts.py <chrome d3.log.json> <our tour output>: the facts of every labelled step, Chrome against our window.
chrome = json.load(open(sys.argv[1]))
ours = {}
for line in open(sys.argv[2]):
    if ': {' in line:
        k, v = line.split(': ', 1)
        ours[k] = json.loads(v)
entries = {e.get('label'): e for e in chrome['entries'] if e.get('op') == 'eval'}
bad = 0
TOLERANT = 'metrics'   # getBBox and text lengths of text elements depend on the fonts; they are compared to within TOL pixels
TOL = 1.5
def diff(a, b, path=''):
    global bad
    if TOLERANT in path.split('.') and isinstance(a, (int, float)) and isinstance(b, (int, float)) and not isinstance(a, bool):
        if abs(a - b) > TOL:
            bad += 1
            print('  DIFF', path, 'chrome=', a, 'ours=', b)
        return
    if isinstance(a, list) and isinstance(b, list) and len(a) == len(b) and a and all(isinstance(x, (int, float)) for x in a + b) and TOLERANT in path.split('.'):
        for i, (x, y) in enumerate(zip(a, b)):
            diff(x, y, path + '[' + str(i) + ']')
        return
    if isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a) | set(b)):
            diff(a.get(k), b.get(k), path + '.' + k)
    elif a != b:
        bad += 1
        print('  DIFF', path, 'chrome=', json.dumps(a), 'ours=', json.dumps(b))
for label in ours:
    print('==', label)
    if label not in entries:
        print('  no Chrome entry'); bad += 1; continue
    diff(entries[label].get('value'), ours[label])
print('divergences:', bad)
