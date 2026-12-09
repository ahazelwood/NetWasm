# Virtual threads proof of concept

`VirtualThreads/` is the library, `Scenarios/` the measured cases (`Baselines/` use no library, `VirtualThreads/` use
it), `Harness/` the runner. One set of scenarios runs on desktop .NET and on NetWasm.

## Run

```powershell
./run-desktop.ps1                       # -> results/desktop.json
./run-netwasm.ps1                       # -> results/netwasm-node.json and results/netwasm-wasmtime.json
./run-netwasm.ps1 -HostName node        # one host only (node | wasmtime | both)
./run-netwasm.ps1 -Optimization O3      # NetWasmOptimization; results/netwasm-node-O3.json. Default is Release's Oz
./run-desktop.ps1 -Filter lock/         # only scenarios whose name contains the text
```

Tools are not on PATH. The scripts put `C:\Program Files\dotnet`, `D:\tools\node-v26.7.0-win-x64` and
`D:\tools\wasmtime-v50.0.1-x86_64-windows` on PATH for their own process only.

Each scenario group (`lock`, `nesting`, ...) runs in its own process. If a process dies (a stack overflow on desktop, a
`call stack exhausted` trap on Wasm), the script records that error against the scenario that was running, then runs
the rest of the group in a new process. Result files are always complete.

## Run by hand

```powershell
dotnet run -c Release --project Harness/Harness.Desktop -- --filter lock/ --out results/x.json
dotnet publish Harness/Harness.NetWasm -c Release -o out/netwasm
node out/netwasm/netwasm.host.mjs --filter lock/
wasmtime run --dir out/netwasm::/netwasm-sidecars out/netwasm/Harness.NetWasm.wasm --filter lock/
```

Arguments: `--filter <substring>`, `--out <file>` (not usable on Wasm hosts, which mount no folders, so the scripts
read the `@@RESULT` lines on stdout instead), `--list`, `--skip a,b`.

The `--dir ...::/netwasm-sidecars` mount on Wasmtime lets the program read type names, so an exception prints as
`PlatformNotSupportedException` rather than `type#203`.

## Method

Per scenario: `Setup()` in a try; warm up (2 runs, then until 50 ms); 7 samples, each repeating `RunAsync()` until at
least 100 ms have elapsed; median of ns per operation (`Stopwatch` time / runs / `OperationsPerRun`), plus min and max.
An exception from `Setup()` or `RunAsync()` is the result, and the harness moves on.

JSON: `{ platform, runtime, results: [ { scenario, group, medianNsPerOp, minNsPerOp, maxNsPerOp, error } ] }`.

## Notes

- `Directory.Build.props`, `Directory.Build.targets` and `Directory.Packages.props` here are empty. They stop the
  repository root's files from applying: those pin the in-repo NetWasm build (0.4.2) and `TreatWarningsAsErrors`, and
  the 0.16.1 SDK needs its own 0.16.1 packages.
- The native stack of a NetWasm program is fixed at 64 KiB (docs/targets-and-outputs.md), and there is no SDK option
  to enlarge it. How deep nested execution can go is therefore also decided by the host's own wasm stack limit.
- `out/` and `bin/`, `obj/` are ignored by git.
