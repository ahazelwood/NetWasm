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
