// Micro-benchmarks: fast-path cost and switch cost of JSPI, core stack switching (wasmfx), asyncify,
// and a poll-after-call (state-machine colouring) build. Run: node --experimental-wasm-wasmfx --expose-gc bench.mjs
import fs from 'node:fs';
const here = new URL('.', import.meta.url);
const load = f => new WebAssembly.Module(fs.readFileSync(new URL(f, here)));
const median = a => [...a].sort((x, y) => x - y)[a.length >> 1];
const now = () => performance.now();
const REPS = 7;
function time(fn) { fn(); const t = []; for (let i = 0; i < REPS; i++) { const s = now(); fn(); t.push(now() - s); } return median(t); }
async function timeAsync(fn) { await fn(); const t = []; for (let i = 0; i < REPS; i++) { const s = now(); await fn(); t.push(now() - s); } return median(t); }
const out = {}; const log = (k, v) => { out[k] = v; console.log(k.padEnd(52), typeof v === 'number' ? v.toFixed(3) : v); };

// ---------- fast path: fib(30) = 1,664,079 calls ----------
const N = 30, CALLS = 2 * 1346269 - 1;
let unwindMode = null;
const plain = new WebAssembly.Instance(load('core.plain.wasm'), { env: { block() {}, save() {}, resume() { return 0; } } }).exports;
let asy; asy = new WebAssembly.Instance(load('core.asyncify.wasm'), { env: { block() { asyBlock(); }, save() {}, resume() { return 0; } } }).exports;
const fx = new WebAssembly.Instance(load('fx.wasm')).exports;
log('fast: fib(30) plain ms', time(() => plain.fib(N)));
log('fast: fib(30) poll-after-call ms', time(() => plain.fib_poll(N)));
log('fast: fib(30) lowered: resume check + poll + cold spill ms', time(() => plain.fib_sm(N)));
log('fast: fib(30) blocking-capable, plain build ms', time(() => plain.fib_a(N)));
log('fast: fib(30) blocking-capable, asyncify build ms', time(() => asy.fib_a(N)));
log('fast: fib(30) in a wasmfx continuation ms', time(() => fx.fib_in_cont(N)));
const pfib = WebAssembly.promising(plain.fib);
log('fast: fib(30) under JSPI promising() ms', await timeAsync(() => pfib(N)));
log('fast: calls per fib(30)', CALLS);

// ---------- switch cost ----------
// asyncify: every block unwinds the whole stack to JS and rewinds it (synchronous; no event loop)
const ASY_DATA = 1024, ASY_END = 1024 + 65536;
const mem = new Int32Array(asy.memory.buffer);
let maxUsed = 0;
function asyBlock() {
  if (asy.asyncify_get_state() === 2) { asy.asyncify_stop_rewind(); return; }
  mem[ASY_DATA >> 2] = ASY_DATA + 8; mem[(ASY_DATA >> 2) + 1] = ASY_END;
  asy.asyncify_start_unwind(ASY_DATA);
}
function asyRun(d, it) {
  let r = asy.deep(d, it);
  while (asy.asyncify_get_state() === 1) {
    asy.asyncify_stop_unwind();
    maxUsed = Math.max(maxUsed, mem[ASY_DATA >> 2] - (ASY_DATA + 8));
    asy.asyncify_start_rewind(ASY_DATA);
    r = asy.deep(d, it);
  }
  return r;
}
const IT = 200000;
for (const d of [1, 16, 64]) {
  maxUsed = 0;
  log(`switch: asyncify unwind+rewind, depth ${d}, ns/switch`, time(() => asyRun(d, IT)) * 1e6 / IT);
  log(`mem: asyncify saved bytes at depth ${d}`, maxUsed);
}
// wasmfx: scheduler in wasm resumes coroutines round robin
for (const d of [1, 16, 64]) {
  for (const th of [2, 1000]) {
    const it = Math.floor(400000 / th);
    log(`switch: wasmfx suspend+resume, depth ${d}, ${th} threads, ns/switch`, time(() => fx.pingpong(th, d, it)) * 1e6 / (th * it));
  }
}
// JSPI: a Suspending import that returns a promise -> suspend, microtask, resume
const JIT = 100000;
{
  let p = Promise.resolve();
  const jsAsync = new WebAssembly.Instance(load('core.plain.wasm'), { env: { block: new WebAssembly.Suspending(() => p), save() {}, resume() { return 0; } } }).exports;
  const deepP = WebAssembly.promising(jsAsync.deep);
  for (const d of [1, 16, 64]) log(`switch: JSPI suspend on resolved promise, depth ${d}, ns/switch`, await timeAsync(() => deepP(d, JIT)) * 1e6 / JIT);
  const jsSync = new WebAssembly.Instance(load('core.plain.wasm'), { env: { block: new WebAssembly.Suspending(() => 0), save() {}, resume() { return 0; } } }).exports;
  const deepS = WebAssembly.promising(jsSync.deep);
  log('call: JSPI Suspending import returning non-promise, ns/call', await timeAsync(() => deepS(1, JIT * 10)) * 1e6 / (JIT * 10));
  const jsPlain = new WebAssembly.Instance(load('core.plain.wasm'), { env: { block() {}, save() {}, resume() { return 0; } } }).exports;
  log('call: ordinary JS import, ns/call', time(() => jsPlain.deep(1, JIT * 10)) * 1e6 / (JIT * 10));
}
// JS reference points
{
  async function f(n) { for (let i = 0; i < n; i++) await undefined; }
  log('ref: JS await (microtask) ns/await', await timeAsync(() => f(JIT)) * 1e6 / JIT);
  function* g() { for (;;) yield; } const it = g();
  log('ref: JS generator yield ns/yield', time(() => { for (let i = 0; i < 1e6; i++) it.next(); }) * 1e6 / 1e6);
}

// ---------- memory per suspended virtual thread ----------
const rss = () => { globalThis.gc?.(); return process.memoryUsage().rss; };
{
  const n = 10000;
  for (const d of [1, 64]) {
    const before = rss(); fx.park(n, d); const after = rss();
    log(`mem: wasmfx parked continuation, depth ${d}, bytes each`, (after - before) / n);
    fx.drop_all(); globalThis.gc?.();
  }
}
{
  const n = 2000;
  const pending = [];
  const inst = new WebAssembly.Instance(load('core.plain.wasm'), { env: { block: new WebAssembly.Suspending(() => new Promise(() => {})), save() {}, resume() { return 0; } } }).exports;
  const deepP = WebAssembly.promising(inst.deep);
  for (const d of [1, 64]) {
    const before = rss();
    for (let i = 0; i < n; i++) pending.push(deepP(d, 1));
    await new Promise(r => setTimeout(r, 50));
    const after = rss();
    log(`mem: JSPI suspended call, depth ${d}, bytes each`, (after - before) / n);
  }
}
fs.writeFileSync(new URL('results.json', here), JSON.stringify({ node: process.version, v8: process.versions.v8, argv: process.execArgv, ...out }, null, 1));
