using VirtualThreads;

namespace Scenarios;

// Nested-execution virtual-thread cases. All run on the calling thread; nothing blocks for real.
public static class VirtualThreadScenarios
{
    public static IScenario[] All => [.. Core, .. DiagScenarios.All];

    private static IScenario[] Core =>
    [
        new Case("lock/vlock-uncontended", 1000, null, VLockUncontended),
        new Case("lock/vmonitor-uncontended", 1000, null, VMonitorUncontended),
        new Case("lock/vmonitor-lockable", 1000, null, VMonitorLockable),
        new Case("lock/vmonitor-lockable-alternating", 1000, null, VMonitorLockableAlternating),
        new Case("semaphore/vsemaphore-uncontended", 1000, null, VSemaphoreUncontended),
        new Case("start-join/vthread", 100, null, StartJoin),
        new Case("fork-join/vtasks-1000", 1000, null, ForkJoin),
        new Case("fork-join/vfork-1000", 1000, null, VForkJoin),
        new Case("fork-join/vfuture-1000", 1000, null, VFutureJoin),
        new Case("handoff/vmre", 100, null, HandoffMre),
        new Case("waitpulse/one-way", 100, null, WaitPulseOneWay),
        // Each level is a nested run: ~1 KB of stack per level on desktop; chain-900 needs roughly 1 MB.
        new Case("nesting/chain-100", 100, () => Chain(100), () => Chain(100)),
        new Case("nesting/chain-900", 900, () => Chain(900), () => Chain(900)),
    ];

    internal sealed class Case : IScenario
    {
        private readonly Action? _setup;
        private readonly Action _run;

        public Case(string name, int operations, Action? setup, Action run)
        {
            Name = name;
            Group = name.Substring(0, name.IndexOf('/'));
            OperationsPerRun = operations;
            _setup = setup;
            _run = run;
        }

        public string Group { get; }
        public string Name { get; }
        public int OperationsPerRun { get; }

        public void Setup()
        {
            VScheduler.Reset();
            _setup?.Invoke();
        }

        public ValueTask RunAsync()
        {
            _run();
            return default;
        }
    }

    private static readonly VLock s_lock = new VLock();
    private static readonly object s_monitorKey = new object();
    private static readonly VSemaphore s_semaphore = new VSemaphore(1, 1);

    private static void VLockUncontended()
    {
        VLock l = s_lock;
        for (int i = 0; i < 1000; i++)
        {
            l.Enter();
            l.Exit();
        }
    }

    private static void VMonitorUncontended()
    {
        object key = s_monitorKey;
        for (int i = 0; i < 1000; i++)
        {
            VMonitor.Enter(key);
            VMonitor.Exit(key);
        }
    }

    private sealed class LockableKey : IVLockable
    {
        public VMonitorState? MonitorState { get; set; }
    }

    private static readonly LockableKey s_lockA = new LockableKey(), s_lockB = new LockableKey();

    private static void VMonitorLockable()
    {
        object key = s_lockA;
        for (int i = 0; i < 1000; i++)
        {
            VMonitor.Enter(key);
            VMonitor.Exit(key);
        }
    }

    private static void VMonitorLockableAlternating()
    {
        object a = s_lockA, b = s_lockB;
        for (int i = 0; i < 1000; i += 2)
        {
            VMonitor.Enter(a);
            VMonitor.Exit(a);
            VMonitor.Enter(b);
            VMonitor.Exit(b);
        }
    }

    private static void VSemaphoreUncontended()
    {
        VSemaphore s = s_semaphore;
        for (int i = 0; i < 1000; i++)
        {
            s.Wait();
            s.Release();
        }
    }

    private static readonly Action s_empty = static () => { };

    private static void StartJoin()
    {
        for (int i = 0; i < 100; i++)
        {
            var t = new VThread(s_empty);
            t.Start();
            t.Join();
        }
    }

    private static readonly Func<int> s_one = static () => 1;

    private static void ForkJoin()
    {
        var tasks = new Task<int>[1000];
        for (int i = 0; i < tasks.Length; i++) tasks[i] = VTasks.Run(s_one);
        int sum = 0;
        for (int i = 0; i < tasks.Length; i++) sum += VTasks.Result(tasks[i]);
        if (sum != 1000) throw new InvalidOperationException("fork-join sum was " + sum);
    }

    private static void VForkJoin()
    {
        var tasks = new VTask<int>[1000];
        for (int i = 0; i < tasks.Length; i++) tasks[i] = VTasks.Fork(s_one);
        int sum = 0;
        for (int i = 0; i < tasks.Length; i++) sum += tasks[i].Result;
        if (sum != 1000) throw new InvalidOperationException("vfork sum was " + sum);
    }

    private static readonly VFuture<int>[] s_futures = new VFuture<int>[1000];

    private static void VFutureJoin()
    {
        var futures = s_futures;
        for (int i = 0; i < futures.Length; i++) futures[i] = VTasks.ForkOnce(s_one);
        int sum = 0;
        for (int i = 0; i < futures.Length; i++) sum += futures[i].Result;
        if (sum != 1000) throw new InvalidOperationException("vfuture sum was " + sum);
    }

    private static readonly Action<object?> s_setEvent = static e => ((VManualResetEvent)e!).Set();

    private static void HandoffMre()
    {
        for (int i = 0; i < 100; i++)
        {
            var e = new VManualResetEvent();
            var t = new VThread(s_setEvent);
            t.Start(e);
            e.Wait();
        }
    }

    private sealed class PulseState
    {
        public bool Ready;
    }

    private static readonly Action<object?> s_producer = static o =>
    {
        var st = (PulseState)o!;
        VMonitor.Enter(st);
        st.Ready = true;
        VMonitor.Pulse(st);
        VMonitor.Exit(st);
    };

    private static void WaitPulseOneWay()
    {
        var st = new PulseState();
        for (int i = 0; i < 100; i++)
        {
            st.Ready = false;
            VMonitor.Enter(st);
            new VThread(s_producer).Start(st);
            while (!st.Ready) VMonitor.Wait(st);
            VMonitor.Exit(st);
        }
    }

    // Thread k starts thread k + 1 and joins it, down to the given depth.
    private static void ChainBody(object? o)
    {
        int remaining = (int)o!;
        if (remaining <= 1) return;
        var t = new VThread(s_chainBody);
        t.Start(remaining - 1);
        t.Join();
    }

    private static readonly Action<object?> s_chainBody = ChainBody;

    private static void Chain(int depth)
    {
        var t = new VThread(s_chainBody);
        t.Start(depth);
        t.Join();
    }
}
