# usage: python summarize.py <pattern-substring,...> tag1 tag2 ...   -> table of median ns/op per platform per tag
import json, sys, os
pats = sys.argv[1].split(',')
tags = sys.argv[2:]
def load(tag, plat):
    p = os.path.join('results','opt',tag, plat+('-O3' if tag.endswith('O3') else '')+'.json')
    if not os.path.exists(p): return {}
    d = json.load(open(p, encoding='utf-8-sig'))
    return {r['scenario']: r['medianNsPerOp'] for r in d['results']}
plats = ['desktop','netwasm-node','netwasm-wasmtime']
names = None
data = {(t,p): load(t,p) for t in tags for p in plats}
allnames = []
for t in tags:
    for p in plats:
        for n in data[(t,p)]:
            if n not in allnames: allnames.append(n)
for n in allnames:
    if not any(x in n for x in pats): continue
    row = []
    for p in plats:
        cells = []
        for t in tags:
            v = data[(t,p)].get(n)
            cells.append('-' if v is None else ('%.1f' % v))
        row.append('/'.join(cells))
    print('%-40s %s' % (n, '  |  '.join(row)))
