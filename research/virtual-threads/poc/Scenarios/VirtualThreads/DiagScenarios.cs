using System.Runtime.CompilerServices;
using VirtualThreads;

namespace Scenarios;

// Cost breakdown pieces for start+join and for the VTasks fork. Each case does 1000 repetitions of one piece, so the
// numbers add up (roughly) to the composite cases; anything that has to be undone to keep the scheduler clean is
// undone inside the run and included in the figure.
internal static class DiagScenarios
{
    private const int N = 1000;

    public static IScenario[] All =>
    [
        new VirtualThreadScenarios.Case("diag/vthread-alloc", N, null, VThreadAlloc),
        new VirtualThreadScenarios.Case("diag/ec-capture-default", N, null, EcCaptureDefault),
        new VirtualThreadScenarios.Case("diag/ec-capture-asynclocal", N, null, EcCaptureAsyncLocal),
        new VirtualThreadScenarios.Case("diag/ec-run-noop-default", N, SetupEcDefault, EcRunDefault),
        new VirtualThreadScenarios.Case("diag/ec-run-noop-asynclocal", N, SetupEcAsyncLocal, EcRunAsyncLocal),
        new VirtualThreadScenarios.Case("diag/enqueue-dequeue", N, null, EnqueueDequeue),
        new VirtualThreadScenarios.Case("diag/blockuntil-true", N, null, BlockUntilTrue),
        new VirtualThreadScenarios.Case("diag/block-entry-true", N, null, BlockEntryTrue),
        new VirtualThreadScenarios.Case("diag/vthread-start-only", N, null, StartOnly),
        new VirtualThreadScenarios.Case("diag/start-rununtilidle", N, null, StartRunUntilIdle),
        new VirtualThreadScenarios.Case("diag/task-startnew-queued", N, null, TaskStartNewQueued),
        new VirtualThreadScenarios.Case("diag/task-startnew-execute", N, null, TaskStartNewExecute),
        new VirtualThreadScenarios.Case("diag/task-result-completed", N, SetupCompletedTask, TaskResultCompleted),
        new VirtualThreadScenarios.Case("diag/cwt-lookup", N, null, CwtLookup),
        new VirtualThreadScenarios.Case("diag/delegate-invoke", N, null, DelegateInvoke),
        new VirtualThreadScenarios.Case("diag/alloc-obj-2f", N, null, Alloc2),
        new VirtualThreadScenarios.Case("diag/alloc-obj-8f", N, null, Alloc8),
        new VirtualThreadScenarios.Case("diag/alloc-obj-16f", N, null, Alloc16),
        new VirtualThreadScenarios.Case("diag/alloc-obj-32f", N, null, Alloc32),
        new VirtualThreadScenarios.Case("diag/alloc-struct-array-16f", N, null, AllocStructArr),
        new VirtualThreadScenarios.Case("diag/monitor-wait-timeout", N, null, MonitorWaitTimeout),
        new VirtualThreadScenarios.Case("diag/monitor-pulse-nowaiter", N, null, MonitorPulseEmpty),
        new VirtualThreadScenarios.Case("diag/pool-stack-rent-return", N, null, PoolRentReturn),
        new VirtualThreadScenarios.Case("diag/mre-alloc", N, null, MreAlloc),
        new VirtualThreadScenarios.Case("lock/vmonitor-alternating", N, null, VMonitorAlternating),
    ];

    private static readonly Action s_empty = static () => { };
    private static readonly Func<object?, bool> s_true = static _ => true;
    private static readonly Func<int> s_one = static () => 1;
    private static readonly AsyncLocal<string?> s_local = new();
    private static readonly ContextCallback s_noopCallback = static _ => { };
    private static ExecutionContext? s_ec;
    private static Task<int>? s_done;
    private static int s_sink;

    private static void VThreadAlloc()
    {
        object? last = null;
        for (int i = 0; i < N; i++) last = new VThread(s_empty);
        GC.KeepAlive(last);
    }

    private static void EcCaptureDefault()
    {
        ExecutionContext? ec = null;
        for (int i = 0; i < N; i++) ec = ExecutionContext.Capture();
        GC.KeepAlive(ec);
    }

    private static void EcCaptureAsyncLocal()
    {
        s_local.Value = "x";
        ExecutionContext? ec = null;
        for (int i = 0; i < N; i++) ec = ExecutionContext.Capture();
        GC.KeepAlive(ec);
        s_local.Value = null;
    }

    private static void SetupEcDefault() => s_ec = ExecutionContext.Capture();

    private static void SetupEcAsyncLocal()
    {
        s_local.Value = "x";
        s_ec = ExecutionContext.Capture();
        s_local.Value = null;
    }

    private static void EcRunDefault()
    {
        ExecutionContext ec = s_ec!;
        for (int i = 0; i < N; i++) ExecutionContext.Run(ec, s_noopCallback, null);
    }

    private static void EcRunAsyncLocal()
    {
        ExecutionContext ec = s_ec!;
        for (int i = 0; i < N; i++) ExecutionContext.Run(ec, s_noopCallback, null);
    }

    private static void EnqueueDequeue()
    {
        var t = new VThread(s_empty);
        for (int i = 0; i < N; i++)
        {
            VScheduler.Enqueue(t);
            VScheduler.Dequeue();
        }
    }

    private static void BlockUntilTrue()
    {
        for (int i = 0; i < N; i++) VScheduler.BlockUntil(s_true, null, "diag");
    }

    private static void BlockEntryTrue()
    {
        for (int i = 0; i < N; i++) VScheduler.Block(s_true, null, "diag", true);
    }

    private static void StartOnly()
    {
        for (int i = 0; i < N; i++) new VThread(s_empty).Start();
        VScheduler.ClearQueue();
    }

    private static void StartRunUntilIdle()
    {
        for (int i = 0; i < N; i++) new VThread(s_empty).Start();
        VScheduler.RunUntilIdle();
    }

    private static void TaskStartNewQueued()
    {
        for (int i = 0; i < N; i++) VTasks.Run(s_one);
        VScheduler.ClearQueue();
    }

    private static void TaskStartNewExecute()
    {
        for (int i = 0; i < N; i++) VTasks.Run(s_one);
        VScheduler.RunUntilIdle();
    }

    private static void SetupCompletedTask() => s_done = Task.FromResult(1);

    private static void TaskResultCompleted()
    {
        int sum = 0;
        for (int i = 0; i < N; i++) sum += VTasks.Result(s_done!);
        s_sink = sum;
    }

    private static readonly ConditionalWeakTable<object, object> s_cwt = new();
    private static readonly ConditionalWeakTable<object, object>.CreateValueCallback s_create = static _ => new object();
    private static readonly object s_key = new object();

    private static void CwtLookup()
    {
        object? v = null;
        for (int i = 0; i < N; i++) v = s_cwt.GetValue(s_key, s_create);
        GC.KeepAlive(v);
    }

    private static void DelegateInvoke()
    {
        Func<object?, bool> f = s_true;
        int n = 0;
        for (int i = 0; i < N; i++) if (f(null)) n++;
        s_sink = n;
    }

    private sealed class O2 { public object? A, B; }
    private sealed class O8 { public object? A, B, C, D, E, F, G, H; }
    private sealed class O16 { public object? A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P; }
    private sealed class O32 { public object? A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, A2, B2, C2, D2, E2, F2, G2, H2, I2, J2, K2, L2, M2, N2, O2, P2; }

    private static void Alloc2() { object? l = null; for (int i = 0; i < N; i++) l = new O2(); GC.KeepAlive(l); }
    private static void Alloc8() { object? l = null; for (int i = 0; i < N; i++) l = new O8(); GC.KeepAlive(l); }
    private static void Alloc16() { object? l = null; for (int i = 0; i < N; i++) l = new O16(); GC.KeepAlive(l); }
    private static void Alloc32() { object? l = null; for (int i = 0; i < N; i++) l = new O32(); GC.KeepAlive(l); }
    private static void AllocStructArr() { var a = new (object?, object?, object?, object?, int, int, int, int)[N]; GC.KeepAlive(a); }

    private static readonly Stack<O16> s_pool = new();
    private static void PoolRentReturn()
    {
        if (s_pool.Count == 0) s_pool.Push(new O16());
        for (int i = 0; i < N; i++)
        {
            O16 o = s_pool.Pop();
            s_pool.Push(o);
        }
    }

    private static readonly object s_waitKey = new object();

    private static void MonitorWaitTimeout()
    {
        object k = s_waitKey;
        VMonitor.Enter(k);
        for (int i = 0; i < N; i++) VMonitor.Wait(k, 1);
        VMonitor.Exit(k);
    }

    private static void MonitorPulseEmpty()
    {
        object k = s_waitKey;
        VMonitor.Enter(k);
        for (int i = 0; i < N; i++) VMonitor.Pulse(k);
        VMonitor.Exit(k);
    }

    private static void MreAlloc()
    {
        object? l = null;
        for (int i = 0; i < N; i++) l = new VManualResetEvent();
        GC.KeepAlive(l);
    }

    private static readonly object s_keyA = new object(), s_keyB = new object();

    private static void VMonitorAlternating()
    {
        object a = s_keyA, b = s_keyB;
        for (int i = 0; i < N; i += 2)
        {
            VMonitor.Enter(a);
            VMonitor.Exit(a);
            VMonitor.Enter(b);
            VMonitor.Exit(b);
        }
    }
}
