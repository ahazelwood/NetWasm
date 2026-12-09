// Reverse-reachability over direct calls in a WAT file: which functions can reach a set of "blocking" functions.
import fs from 'node:fs';
const [,, file, ...targets] = process.argv;
const lines = fs.readFileSync(file, 'utf8').split('\n');
const funcs = []; let cur = null; const idx = new Map();
const imports = [];
for (const l of lines) {
  let m = l.match(/^\s*\(import .*\(func \$?(\S+?) /) || l.match(/^\s*\(import "([^"]+)" "([^"]+)" \(func/);
  if (/^\s*\(import/.test(l) && /\(func/.test(l)) { const n = (l.match(/\(func \$(\S+)/)||[])[1] || ('import'+imports.length); imports.push(n); idx.set(n, funcs.length); funcs.push({name:n, calls:new Set(), ind:false, size:0, imp:true}); continue; }
  m = l.match(/^\s*\(func (\$("[^"]+"|\S+))/);
  if (m) { cur = {name:m[2].replace(/^"|"$/g,''), calls:new Set(), ind:false, size:0}; idx.set(cur.name, funcs.length); funcs.push(cur); continue; }
  if (!cur) continue;
  cur.size++;
  const c = l.match(/^\s*(?:return_)?call (\$("[^"]+"|\S+)|\d+)/);
  if (c) cur.calls.add((c[2]||c[1]).replace(/^"|"$/g,''));
  if (/call_indirect|call_ref/.test(l)) cur.ind = true;
}
const callers = new Map();
for (const f of funcs) for (const c of f.calls) { if (!callers.has(c)) callers.set(c, []); callers.get(c).push(f); }
function closure(seed, withIndirect) {
  const seen = new Set(); const q = [];
  for (const f of funcs) if (seed(f)) { seen.add(f); q.push(f); }
  if (withIndirect) for (const f of funcs) if (f.ind && !seen.has(f)) { seen.add(f); q.push(f); } // any indirect call may reach a blocker
  while (q.length) { const f = q.pop(); for (const c of callers.get(f.name)||[]) if (!seen.has(c)) { seen.add(c); q.push(c); } }
  return seen;
}
const defined = funcs.filter(f=>!f.imp); const tot = defined.reduce((a,f)=>a+f.size,0);
for (const t of targets) {
  const re = new RegExp(t);
  for (const ind of [false, true]) {
    const s = [...closure(f => re.test(f.name), ind)].filter(f=>!f.imp);
    const lines = s.reduce((a,f)=>a+f.size,0);
    console.log(`${t} indirect=${ind}: ${s.length}/${defined.length} funcs (${(100*s.length/defined.length).toFixed(1)}%), ${(100*lines/tot).toFixed(1)}% of instrs`);
  }
}
console.log('funcs with call_indirect/call_ref:', defined.filter(f=>f.ind).length);
