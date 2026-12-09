# Virtual threads: micro-benchmarks

Measurements behind the virtual-threads design note. Not part of the build.

Tools: Node 26.7.0 (V8 14.6), wasm-tools 1.256.0, Binaryen wasm-opt 132.

```sh
wasm-tools parse core.wat -o core.src.wasm
wasm-opt -O2 core.src.wasm -o core.plain.wasm
wasm-opt --asyncify --pass-arg=asyncify-imports@env.block -O2 core.src.wasm -o core.asyncify.wasm
wasm-tools parse fx.wat -o fx.wasm
wasm-tools parse eh.wat -o eh.wasm
node --experimental-wasm-wasmfx --expose-gc bench.mjs   # writes results.json
node --experimental-wasm-wasmfx eh.mjs
```

- `core.wat`: the same recursion compiled plain, with a poll after each call, as a lowered method
  (prologue resume check, poll, cold spill path), and as an asyncify-instrumented function; `deep` recurses to a
  depth and then blocks repeatedly (the switch benchmark for asyncify and JSPI).
- `fx.wat`: core stack switching (`cont.new`/`resume`/`suspend`): a scheduler loop in Wasm resuming N
  coroutines round robin, a parked-continuation memory test, and the recursion run inside a continuation.
- `eh.wat`/`eh.mjs`: an exnref `try_table` around a JSPI suspension, and an exception thrown inside a
  continuation after a suspend/resume.
- `colour.mjs <module.wat> <regex>...`: reverse reachability over direct calls in a printed module: the share of
  functions (and instructions) that can reach the functions the regex names, with and without treating every
  `call_indirect`/`call_ref` as reaching them.

`results-run1.txt` and `results-run2.txt` are two consecutive runs on the same Windows 11 machine.
