using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using VirtualThreads;

namespace Conformance;

// Differential probes: each prints one deterministic line. Run on desktop and on NetWasm and diff the outputs; any
// difference is either a platform limit or a NetWasm bug (see research/virtual-threads/netwasm-findings.md).
static class Probes
{
    static readonly AsyncLocal<string?> s_local = new();

    public static void RunAll(Action<string, Func<string>> probe)
    {
        probe("ec.capture-default-same", () => (ExecutionContext.Capture() == ExecutionContext.Capture()).ToString());
        probe("ec.capture-asynclocal-same", () =>
        {
            s_local.Value = "a";
            bool same = ExecutionContext.Capture() == ExecutionContext.Capture();
            s_local.Value = null;
            return same.ToString();
        });
        probe("ec.suppressflow", () =>
        {
            using var _ = ExecutionContext.SuppressFlow();
            return (ExecutionContext.Capture() == null) + " " + ExecutionContext.IsFlowSuppressed();
        });
        probe("ec.run-restores", () =>
        {
            s_local.Value = "outer";
            s_local.Value = "captured";
            var ec = ExecutionContext.Capture()!;
            s_local.Value = "outer";
            string inside = "";
            ExecutionContext.Run(ec, _ => { inside = s_local.Value!; s_local.Value = "changed"; }, null);
            return inside + "/" + s_local.Value;
        });
        probe("asynclocal.notifications", () =>
        {
            var log = new StringBuilder();
            var al = new AsyncLocal<int>(a => log.Append(a.PreviousValue).Append("->").Append(a.CurrentValue).Append(a.ThreadContextChanged ? "T " : "V "));
            al.Value = 1;
            var ec = ExecutionContext.Capture()!;
            al.Value = 2;
            ExecutionContext.Run(ec, _ => { }, null);
            return log.ToString();
        });
        probe("cwt.collect", () =>
        {
            var t = new ConditionalWeakTable<object, object>();
            WeakReference w = Fill(t);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            return "alive=" + w.IsAlive;
        });
        probe("weakref.collect", () =>
        {
            WeakReference w = MakeWeak();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            return "alive=" + w.IsAlive;
        });
        probe("gc.allocated-bytes", () =>
        {
            long a = GC.GetAllocatedBytesForCurrentThread();
            var x = new byte[1000];
            long b = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(x);
            return (b - a >= 1000).ToString();
        });
        probe("gc.collectioncount", () =>
        {
            int c = GC.CollectionCount(0);
            GC.Collect();
            return (GC.CollectionCount(0) > c).ToString();
        });
        probe("exc.stacktrace", () =>
        {
            try { Thrower(); } catch (Exception e) { return (e.StackTrace ?? "null").Contains("Thrower").ToString(); }
            return "no throw";
        });
        probe("exc.dispatchinfo", () =>
        {
            Exception? saved = null;
            try { Thrower(); } catch (Exception e) { saved = e; }
            try { ExceptionDispatchInfo.Throw(saved!); } catch (Exception e) { return (e == saved) + " " + (e.StackTrace ?? "").Contains("Thrower"); }
            return "no throw";
        });
        probe("exc.filter-order", () =>
        {
            var log = new StringBuilder();
            try
            {
                try { throw new InvalidOperationException(); }
                finally { log.Append("F1 "); }
            }
            catch (Exception) when (Log(log, "W")) { log.Append("C "); }
            return log.ToString();
        });
        probe("exc.rethrow-preserves", () =>
        {
            try { try { Thrower(); } catch { throw; } } catch (Exception e) { return (e.StackTrace ?? "").Contains("Thrower").ToString(); }
            return "no throw";
        });
        probe("exc.nested-finally", () =>
        {
            var log = new StringBuilder();
            try { try { throw new Exception("a"); } finally { try { throw new Exception("b"); } catch { log.Append("inner "); } log.Append("fin "); } }
            catch (Exception e) { log.Append(e.Message); }
            return log.ToString();
        });
        probe("exc.type-names", () =>
        {
            return string.Join(",", Catch(() => { object o = "x"; _ = (int)o; }), Catch(() => { int[] a = new int[1]; a[2] = 0; }),
                Catch(() => { string s = null!; _ = s.Length; }), Catch(() => { _ = 1 / int.Parse("0"); }), Catch(() => { checked { _ = int.MaxValue + int.Parse("1"); } }));
        });
        probe("task.aggregate", () =>
        {
            var t = VTasks.Run<int>(() => throw new FormatException("f"));
            VScheduler.RunUntilIdle();
            try { t.Wait(); } catch (AggregateException e) { return e.InnerException!.GetType().Name; }
            return "no throw";
        });
        probe("task.continuation-on-vscheduler", () =>
        {
            var log = new StringBuilder();
            var t = VTasks.Run(() => log.Append("run "));
            var c = t.ContinueWith(_ => log.Append("cont "), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, VTaskScheduler.Instance);
            VTasks.Wait(c);
            return log.ToString();
        });
        probe("task.default-scheduler-run-completes-by-wait", () =>
        {
            var t = Task.Run(() => 7);
            // On a platform with no pool threads the default scheduler may never run this.
            return t.IsCompleted ? "completed-eagerly" : "pending";
        });
        probe("task.completed-continuation-inline", () =>
        {
            var log = new StringBuilder();
            Task.CompletedTask.ContinueWith(_ => log.Append("c"), TaskContinuationOptions.ExecuteSynchronously);
            return log.ToString();
        });
        probe("monitor.builtin-reentry", () =>
        {
            var o = new object();
            lock (o) { lock (o) { return Monitor.IsEntered(o).ToString(); } }
        });
        probe("monitor.builtin-wait", () => Catch(() => { var o = new object(); lock (o) { Monitor.Wait(o, 1); } }));
        probe("monitor.builtin-wait-timeout0", () => { var o = new object(); try { lock (o) { return Monitor.Wait(o, 0).ToString(); } } catch (Exception e) { return e.GetType().Name; } });
        probe("thread.start", () => Catch(() => new Thread(() => { }).Start()));
        probe("thread.sleep0", () => Catch(() => Thread.Sleep(0)));
        probe("thread.sleep1", () => Catch(() => Thread.Sleep(1)));
        probe("thread.yield", () => Catch(() => Thread.Yield()));
        probe("spinwait", () => Catch(() => { var s = new SpinWait(); s.SpinOnce(); }));
        probe("interlocked", () => { int x = 1; Interlocked.Increment(ref x); return Interlocked.CompareExchange(ref x, 9, 2) + " " + x; });
        probe("threadstatic", () => ThreadStaticHolder.Value++ + "," + ThreadStaticHolder.Value);
        probe("currentthread-id", () => (Environment.CurrentManagedThreadId > 0).ToString());
        probe("lazy", () => new Lazy<int>(() => 5).Value.ToString());
        probe("static-lambda-cached", () => (Cached() == Cached()).ToString());
        probe("ref-struct-using", () => { var l = new VLock(); using (l.EnterScope()) { return l.RecursionCount.ToString(); } });
        probe("stackalloc-span", () => { Span<int> s = stackalloc int[4]; s[3] = 7; return s[3].ToString(); });
        probe("double-format", () => (1.0 / 3).ToString("R") + " " + 1e21.ToString() + " " + float.MaxValue.ToString() + " " + (0.1 + 0.2).ToString("R"));
        probe("string-interp", () => $"{12345.678:N2}|{255:X}|{DateTime.MinValue:yyyy}");
        probe("stopwatch", () => (Stopwatch.Frequency > 0 && Stopwatch.GetTimestamp() >= 0).ToString());
        probe("tickcount", () => (Environment.TickCount64 >= 0).ToString());
        probe("ensure-stack", () => RuntimeHelpers.TryEnsureSufficientExecutionStack().ToString());
        probe("interface-cast-null", () => { object? o = null; return (o is IVLockable).ToString(); });
        probe("generic-static-cache", () => (Gen<int>.Cache == Gen<int>.Cache) + " " + (Gen<string>.Cache == Gen<string>.Cache));
        probe("async-await-completed", () => { int r = AsyncSum().GetAwaiter().GetResult(); return r.ToString(); });
        probe("valuetask-default", () => { ValueTask v = default; return v.IsCompletedSuccessfully.ToString(); });
        probe("array-clear-ring", () => { var a = new object?[8]; a[3] = "x"; Array.Clear(a); return (a[3] == null).ToString(); });
        probe("array-resize", () => { var a = new int[2]; a[1] = 5; Array.Resize(ref a, 8); return a[1] + "," + a.Length; });
        probe("queue-enqueue-wrap", () => { var q = new Queue<int>(); for (int i = 0; i < 40; i++) { q.Enqueue(i); if (i % 3 == 0) q.Dequeue(); } return q.Count + "," + q.Peek(); });
    }

    static int Add(int a, int b) => a + b;

    static async Task<int> AsyncSum()
    {
        int a = await Task.FromResult(1);
        int b = await new ValueTask<int>(2);
        return Add(a, b);
    }

    static Func<int> Cached()
    {
        Func<int> f = static () => 1;
        return f;
    }

    static class Gen<T>
    {
        public static readonly Func<T?> Cache = static () => default;
    }

    static class ThreadStaticHolder
    {
        [ThreadStatic] public static int Value;
    }

    static WeakReference Fill(ConditionalWeakTable<object, object> t)
    {
        var k = new object();
        t.Add(k, new object());
        return new WeakReference(k);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference MakeWeak() => new WeakReference(new object());

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Thrower() => throw new InvalidOperationException("t");

    static bool Log(StringBuilder sb, string s) { sb.Append(s).Append(' '); return true; }

    static string Catch(Action a)
    {
        try { a(); return "ok"; }
        catch (Exception e) { return e.GetType().Name; }
    }
}
