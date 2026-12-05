import json, sys
chrome = json.load(open(sys.argv[1]))
ours = {}
for line in open(sys.argv[2]):
    if ': {' in line:
        k, v = line.split(': ', 1)
        ours[k] = json.loads(v)
pairs = [('mounted','mounted'),('count set from outside','count set from C#'),('after clicking +step','clicked +step'),('after clicking the second tab','clicked second tab'),('after ArrowRight','ArrowRight'),('after typing','typed'),('title slot filled from outside','title slot filled'),('light DOM edited from outside','light DOM edited')]
entries = {e.get('label'): e for e in chrome['entries'] if e.get('op') == 'eval'}
bad = 0
def diff(a, b, path=''):
    global bad
    if isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a) | set(b)):
            diff(a.get(k), b.get(k), path + '.' + k)
    elif a != b:
        bad += 1
        print('  DIFF', path, 'chrome=', json.dumps(a), 'ours=', json.dumps(b))
for c, o in pairs:
    v = entries[c].get('value')
    print('==', c)
    diff(v, ours.get(o))
print('divergences:', bad)
