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

# independent re-check of items 4-8 and the thread-lifetime table
dotnet publish poc\Verify\Verify.NetWasm -c Release -o poc\out\verify
node poc\out\verify\netwasm.host.mjs all
dotnet run --project poc\Verify\Verify.Desktop -c Release -- all
```

All unit tests of the library (42 on the NetWasm build) pass on NetWasm on both hosts, and 40 of the 46 probes give identical results on
desktop and NetWasm. The differences are listed below. Items 1-3 remain likely bugs; items 4-8 turned out
not to be bugs on re-checking (see the note before item 4).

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
Items 4-8 were first recorded as bugs from a probe batch. An independent re-check (`poc/Verify/`, run on desktop .NET
10.0, NetWasm 0.16.1 under Node 26.7 and under Wasmtime 50; Node and Wasmtime agree on every line) shows none of them is
a NetWasm bug. Two point at small gaps in NetWasm's documentation.

4. **`Math.Round(double, int)` follows .NET 11, not .NET 10. Not a bug; undocumented.** NetWasm rounds the exact
   binary value: `Math.Round(2.45, 1)` is 2.5, because 2.45 is stored as 2.4500000000000001776, just above the
   midpoint. `Math.Round(2.675, 2)` is 2.67, because 2.675 is stored as 2.6749999999999998224, just below it.
   Desktop .NET 10 scales by a power of ten first and rounds the product, giving 2.4 and 2.68. The first version
   of this note had the direction reversed. The difference covers `MidpointRounding.AwayFromZero` (2.675 gives 2.67
   against 2.68) and `MathF.Round` (2.45f gives 2.5 against 2.4), not only the default mode. `decimal.Round` agrees.
   NetWasm's code is ported from dotnet/runtime `release/11.0` (`src/NetWasm.CoreLib/Number.Rounding.cs:3`), where
   "Fix incorrect rounding in Math.Round and MathF.Round with digits" (https://github.com/dotnet/runtime/pull/130574)
   made the result correctly rounded. NetWasm's behaviour-differences ledger (`docs/spec-deviations.md`) and
   `docs/corelib-runtime.md:22-36` record the similar .NET 11 choice for `double` to `decimal`, but not this one.
   Worth a one-line ledger entry, since money code ported from .NET 10 can change by one cent.
5. **Culture behaviour is .NET's invariant globalization mode. Not a bug; one doc sentence is wrong.** NetWasm always
   runs the invariant mode (`src/NetWasm.CoreLib/Globalization/CompareInfo.NetWasm.cs:3-6`). Desktop run with
   `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` gives exactly what NetWasm gives:
   - the current culture is `""`;
   - `new CultureInfo("de-DE")` throws `CultureNotFoundException`;
   - `0.5.ToString("P1")` is `50.0 %`, and infinity formats as `Infinity`;
   - `string.Compare("a", "B", StringComparison.InvariantCulture)` is 31, the ordinal answer.

   `docs/corelib-runtime.md:57-60` says an explicit culture-sensitive `StringComparison` throws
   `PlatformNotSupportedException`, but NetWasm 0.16.1 compares ordinally instead, as .NET's invariant mode does.
   That doc sentence is out of date or the behaviour is unintended.
6. **Console output of non-ASCII text is correct. Not a bug.** On both hosts, NetWasm writes valid UTF-8 bytes
   (`caf\xC3\xA9 \xE6\x97\xA5\xE6\x9C\xAC \xF0\x9F\x98\x80`, checked with `xxd`), and `Console.OutputEncoding` is
   UTF-8. The corruption came from the PowerShell pipeline that captured the output: desktop .NET's own output was
   corrupted the same way in that capture, with its console on code page 437.
7. **Reflection and `Activator` with a runtime `Type` throw `PlatformNotSupportedException`. Documented limit.**
   `typeof(T).GetProperties()`, `GetMethods()` and `Activator.CreateInstance(typeof(T))` throw, for concrete types as
   well as abstract ones. Broad reflection is outside NetWasm's profile (`docs/LIMITATIONS.md:16`,
   `docs/corelib-runtime.md:50-51`). The CoreLib assembly name in `Type.FullName` (`NetWasm.CoreLib, Version=0.0.0.0`)
   is recorded in `docs/spec-deviations.md:39`.
8. **`GC.MaxGeneration` is 0, so `GC.GetGeneration` is always 0. Not a bug.** The collector has no generations
   (desktop: 2, and 1 after a collect). Code that branches on generation numbers sees a single generation.

## Lifetime of finished virtual threads (measured)

`poc/Verify/Lifetime.cs` builds 1,000 of each case in a method that is not inlined, keeps only `WeakReference`s,
collects three times, and counts the survivors. Results are identical on desktop, Node and Wasmtime; NetWasm's
`WeakReference` and `ConditionalWeakTable` (value dies with its key) work as on desktop.

| Case | Survivors of 1,000 |
| --- | ---: |
| Started and joined, not referenced | 0 |
| Started, run, never joined | 0 |
| Faulted, never joined (its exception is lost) | 0 |
| Deadlocked worker, after its deadlock exception | 0 of 1 |
| Finished but still referenced: its closure | 1,000, now 0 (see below) |
| Started, never run | 1,000: the run queue holds them; 0 after `VScheduler.Reset` |
| Objects locked with `VMonitor` | 1: the one-entry cache holds the last key until `VMonitor.ClearCache` |
| Finished thread that left a `VLock` held | 1: the lock's owner field holds it |
| Pooled lazy fork (`ForkOnce`) never joined: its closure | 0 |

- **Fixed.** A finished thread that something still referenced (a joiner, a lock's owner field, user code) kept its
  body delegate, and through it the closure's captured state. `VThread.RunBody` now clears the delegate and argument
  before running the body.
- **Memory stays flat.** Repeated rounds of 20,000 start+join leave a constant heap: 112 KB on NetWasm, 290 KB on
  desktop.
- **Cost of holding a finished thread:** 72 bytes on NetWasm, 136 on desktop.
- **The pool never shrinks.** The pooled fork's pool grows to the largest number of outstanding forks and keeps them:
  10,000 outstanding forks leave 532 KB on NetWasm (909 KB on desktop) for the life of the program. A cap would bound
  this.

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
