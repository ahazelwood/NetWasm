# NetWasm findings from the virtual-threads proof of concept

Found while running the same code on desktop .NET 10 and on NetWasm 0.16.1 (Node and Wasmtime hosts). Everything here
was reproduced with `poc/Conformance` (differential probes plus the unit tests compiled for NetWasm) and the harness in
`poc/Harness`. "Bug" means behaviour that looks unintended; "limit" means a documented or plausible platform limit that
still matters for this work.

How to reproduce:

```powershell
dotnet publish poc\Conformance\Conformance.NetWasm -c Release -o poc\out\conf
node poc\out\conf\netwasm.host.mjs            # tests + probes ("PROBE name = value" lines)
node poc\out\conf\netwasm.host.mjs info       # a few one-off checks
node poc\out\conf\netwasm.host.mjs deep       # stack depth probe (traps, see 2)
wasmtime run -W max-wasm-stack=2097152 --dir "poc\out\conf::/netwasm-sidecars" poc\out\conf\Conformance.NetWasm.wasm
dotnet run --project poc\Conformance\Conformance.Desktop    # the same probes on desktop, to diff
```

All unit tests of the library (42 on the NetWasm build) pass on NetWasm on both hosts, and 40 of the 46 probes give identical results on
desktop and NetWasm. The differences are listed below.

## Bugs / likely bugs

1. **`Exception.StackTrace` is empty.** `try { throw ... } catch (Exception e) { e.StackTrace }` returns `""` on both
   hosts; desktop returns the frames. `ExceptionDispatchInfo.Throw` and a plain `throw;` also lose the original frames
   (probes `exc.stacktrace`, `exc.dispatchinfo`, `exc.rethrow-preserves`). Exception identity, type, message, filter
   order and `finally` order all match desktop. Impact: the library stores an exception from a virtual thread and
   rethrows it at `Join`; on NetWasm the original throw site cannot be seen.
2. **`RuntimeHelpers.TryEnsureSufficientExecutionStack()` always returns true; stack exhaustion is an uncatchable trap.**
   Recursing until the stack runs out never sees `false` (probe `deep`). Wasmtime reports `wasm trap: call stack
   exhausted` (default `max-wasm-stack` is 512 KB); the Node host reports only
   `hostFailure: host.command-invoke: The execution host could not invoke the canonical command.` with no mention of the
   stack. There is no `InsufficientExecutionStackException`, so code cannot degrade gracefully: the nesting limit of
   1,000 in the library needs about 1 MB of Wasm stack (9 wasm frames, roughly 0.6-1 KB per level) and a smaller stack
   kills the process at chain-900.
3. **`SpinWait.SpinOnce()` throws `PlatformNotSupportedException`** ("SpinWait native yielding is not supported on this
   NetWasm platform"). `Thread.SpinWait(n)`, `Thread.Yield()` and `Thread.Sleep(n)` work (`Sleep(20)` takes 27-30 ms).
   On a single thread a spin could simply return, and any library that spins before blocking (many BCL and
   third-party types) fails for no benefit. `ManualResetEventSlim.Wait()` on a set event and `Wait(0)` on an unset one
   work; only real blocking throws.
4. **`Math.Round(double, int)` rounds differently from desktop.** `Math.Round(2.45, 1)` is 2.5 (desktop 2.4),
   `Math.Round(2.675, 2)` is 2.68 (2.67) and `Math.Round(-2.45, 1)` is -2.5 (-2.4). Desktop rounds the exact binary
   value (2.45 is slightly below the midpoint); NetWasm appears to scale by a power of ten and round the product.
   `Math.Round(double)`, `decimal.Round` and the `MidpointRounding.ToZero`/`AwayFromZero` forms at the same inputs
   agree, so only the digits overload with the default mode differs (probes `math.rounding`, `math.round-digits`).
5. **ICU-dependent behaviour is missing.** There is one invariant culture: `CultureInfo.CurrentCulture.Name` is `""`
   (desktop `en-US`), `new CultureInfo("de-DE")` and `fr-FR` throw `CultureNotFoundException`, `PercentPositivePattern`
   is 0 so `0.5.ToString("P1")` gives `50.0 %` (desktop `50.0%`), and infinity formats as `Infinity` (desktop `∞`).
   Culture-aware comparison is ordinal: `string.Compare("a", "B", StringComparison.InvariantCulture)` is 31 (desktop -1).
   `"ß".ToUpperInvariant()` and `string.Equals("ß", "SS", InvariantCultureIgnoreCase)` match desktop.
6. **Console output of non-ASCII text is corrupted.** `Console.WriteLine("café 日本")` prints `?` or the
   replacement character for characters outside ASCII on both hosts, although the strings themselves are intact
   (`Encoding.UTF8` round-trips, lengths and text elements match desktop). Any result line containing non-ASCII text
   must be escaped.
7. **Reflection and `Activator`**: `typeof(T).GetProperties()` throws `PlatformNotSupportedException`, and
   `Activator.CreateInstance(typeof(AbstractType))` throws `PlatformNotSupportedException` instead of
   `MissingMethodException`. `Type.FullName` of a generic type reports the assembly as `NetWasm.CoreLib, Version=0.0.0.0`
   (desktop `System.Private.CoreLib, Version=10.0.0.0, ..., PublicKeyToken=7cec85d7bea7798e`).
8. **`GC.GetGeneration` of a fresh object after `GC.Collect()` is 0** (desktop 1, promoted). Harmless unless code
   relies on generation numbers.

## Limits worth knowing

9. **Blocking waits throw** (as designed): `Thread.Start`, `Monitor.Wait(o, 1)`, `Task.Wait` on an incomplete task
   (including `Task.Delay(1).Wait()`), `ManualResetEventSlim` blocking waits. `Monitor.Wait(o, 0)` returns false.
   `Task.Run` queues to a default scheduler that nothing drains (`Task.Run(() => 7).IsCompleted` is false right after).
10. **Clock resolution differs by host.** `Stopwatch.Frequency` is 1e9 on both, but the smallest observed step is about
   30,000 ns on Node and 200 ns on Wasmtime (desktop: 100 ns). Fine for the 100 ms samples of the harness, useless for
   timing a single operation.
11. **A trap message loses the type names without the sidecar.** Under Wasmtime without a mounted
   `/netwasm-sidecars`, the runtime prints `NetWasm: skipped /netwasm-sidecars/...type-symbols` on stderr and error
   messages read `type#206: ...` instead of `PlatformNotSupportedException: ...`. The stderr line also makes PowerShell
   report a `NativeCommandError` even when the program succeeded (`run-netwasm.ps1` mounts the directory to avoid it).
- `Environment`: `Version` reports 0.16.1 (desktop 10.0.16), `OSVersion` is `Other 1.0.0.0`, `ProcessorCount` is 1,
  `Is64BitProcess` is false and `IntPtr.Size` is 4 (wasm32), `Vector<int>.Count` is 4 (desktop 8). Not bugs, but
  code that sizes structures by pointer width or SIMD width behaves differently.
- `File.WriteAllText` to the temp directory throws `UnauthorizedAccessException` (no writable preopen unless one is
  mounted).

## Performance observations (not bugs)

All numbers are medians from `poc/results/opt/*`; desktop in brackets.

- **Allocation costs about 20 ns per object whatever its size** (2 to 32 reference fields: 18.6 to 20.8 ns on Node,
  20 to 22 ns on Wasmtime; desktop 1.5 to 7.8 ns and grows with size). A struct array element costs 0.7-2 ns. So on
  NetWasm the number of objects matters and their size does not: cutting a field is worthless, cutting an object
  saves about 20 ns.
- `ExecutionContext.Run` with a no-op costs 15 ns (2.4), and 24-30 ns with an `AsyncLocal` set (4.3). `Capture` is
  cheap (0.4-2 ns).
- `ConditionalWeakTable.GetValue` costs 10-15 ns (5.4).
- A delegate call costs 1.6-2.4 ns (0.2) and a generic struct condition is cheaper than it.
- TPL is expensive: `Task.Factory.StartNew` on a custom scheduler costs 104-114 ns and running it adds about 100 ns
  (desktop 24 and 32). The 1,000-item fork/join with TPL tasks costs 230-270 ns per item against 54-57 for a pooled
  lazy fork.
- Occasional large outliers (a max of 188,000 ns against a 300 ns median in `fork-join/vtasks-1000`) look like
  collection pauses; medians are stable, maxima are not.
- `Dictionary`/`Queue`/`Array.Clear`/`Array.Resize`, interlocked operations, `ThreadStatic`, `Lazy`, string and
  double formatting, `stackalloc`, interface casts, async/await on completed tasks, `AsyncLocal` change notifications,
  `ConditionalWeakTable` and `WeakReference` collection after `GC.Collect()`, `GC.GetAllocatedBytesForCurrentThread`
  and `GC.CollectionCount` all behaved like desktop.
