// Can finished virtual threads, their closures and lock state be collected? Each check builds the objects in a
// method that is not inlined, keeps only WeakReferences, collects, and reports how many survived.
using System.Runtime.CompilerServices;
using VirtualThreads;

static class Lifetime
{
    const int N = 1000;

    static void R(string key, Func<object?> f)
    {
        string v;
        try { v = Convert.ToString(f(), System.Globalization.CultureInfo.InvariantCulture) ?? "null"; }
        catch (Exception e) { v = "THROWS " + e.GetType().Name + ": " + e.Message; }
        Console.WriteLine($"{key} = {v}");
    }

    static int Alive(WeakReference[] refs)
    {
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        int n = 0;
        foreach (var r in refs) if (r.IsAlive) n++;
        return n;
    }

    sealed class Payload { public byte[] Data = new byte[1024]; }

    public static void Run()
    {
        VScheduler.Reset();
        R("gc.weakref.plain", () => Alive(Plain()));
        R("gc.cwt.value-dies-with-key", () => Alive(CwtValues()));
        R("vt.joined.thread", () => Alive(Joined(out _, keepThreads: false)));
        R("vt.joined.closure", () => { Joined(out var c, keepThreads: false); return Alive(c); });
        R("vt.joined-and-held.closure", () => { Joined(out var c, keepThreads: true, out var held); int a = Alive(c); GC.KeepAlive(held); return a; });
        R("vt.ran-never-joined.thread", () => Alive(RanNotJoined()));
        R("vt.faulted-never-joined.thread", () => Alive(Faulted()));
        R("vt.started-never-run.thread", () => { var w = StartedOnly(); int a = Alive(w); VScheduler.Reset(); return a; });
        R("vt.started-never-run.after-reset", () => { var w = StartedOnly(); VScheduler.Reset(); return Alive(w); });
        R("vt.deadlocked-worker.thread", () => Alive(DeadlockedWorker()));
        R("vmonitor.locked-objects", () => Alive(MonitorObjects()));
        R("vmonitor.locked-objects.after-clearcache", () => { var w = MonitorObjects(); VMonitor.ClearCache(); return Alive(w); });
        R("vlock.abandoned.owner-thread", () => { var (l, w) = Abandoned(); int a = Alive(w); GC.KeepAlive(l); return a; });
        R("vfuture.unjoined.closure", () => Alive(FuturesNotJoined()));
        R("memory.steady-state", () => SteadyState());
        R("memory.bytes-per-finished-thread", () => BytesPerThread());
        R("memory.pooled-futures-after-burst", () => PoolAfterBurst());
        VScheduler.Reset();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] Plain()
    {
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) w[i] = new WeakReference(new Payload());
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] CwtValues()
    {
        var t = new ConditionalWeakTable<object, Payload>();
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) { var v = new Payload(); t.Add(new object(), v); w[i] = new WeakReference(v); }
        GC.KeepAlive(t);
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] Joined(out WeakReference[] closures, bool keepThreads) => Joined(out closures, keepThreads, out _);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] Joined(out WeakReference[] closures, bool keepThreads, out VThread[] held)
    {
        var w = new WeakReference[N]; closures = new WeakReference[N]; held = keepThreads ? new VThread[N] : [];
        for (int i = 0; i < N; i++)
        {
            var p = new Payload();
            var t = new VThread(() => p.Data[0]++);
            t.Start(); t.Join();
            w[i] = new WeakReference(t); closures[i] = new WeakReference(p);
            if (keepThreads) held[i] = t;
        }
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] RanNotJoined()
    {
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) { var t = new VThread(() => { }); t.Start(); w[i] = new WeakReference(t); }
        VScheduler.RunUntilIdle();
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] Faulted()
    {
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) { var t = new VThread(() => throw new InvalidOperationException()); t.Start(); w[i] = new WeakReference(t); }
        VScheduler.RunUntilIdle();
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] StartedOnly()
    {
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) { var t = new VThread(() => { }); t.Start(); w[i] = new WeakReference(t); }
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] DeadlockedWorker()
    {
        var w = new WeakReference[1];
        var gate = new object();
        var t = new VThread(() => { VMonitor.Enter(gate); VMonitor.Wait(gate); VMonitor.Exit(gate); });
        t.Start();
        w[0] = new WeakReference(t);
        try { VScheduler.RunUntilIdle(); } catch (Exception) { }
        try { t.Join(); } catch (Exception) { }
        VMonitor.ClearCache();
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] MonitorObjects()
    {
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) { var o = new Payload(); VMonitor.Enter(o); VMonitor.Exit(o); w[i] = new WeakReference(o); }
        return w;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (VLock, WeakReference[]) Abandoned()
    {
        var l = new VLock();
        var t = new VThread(() => l.Enter()); // exits without releasing the lock
        t.Start(); t.Join();
        return (l, [new WeakReference(t)]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] FuturesNotJoined()
    {
        var w = new WeakReference[N];
        for (int i = 0; i < N; i++) { var p = new Payload(); VTasks.ForkOnce(() => p.Data[0]++); w[i] = new WeakReference(p); }
        VScheduler.RunUntilIdle();
        return w;
    }

    static string SteadyState()
    {
        long Round()
        {
            for (int k = 0; k < 20_000; k++) { var p = new Payload(); var t = new VThread(() => p.Data[0]++); t.Start(); t.Join(); }
            for (int i = 0; i < 3; i++) GC.Collect();
            return GC.GetTotalMemory(true);
        }
        long a = Round(), b = Round(), c = Round(), d = Round();
        return $"after rounds of 20k start+join: {a / 1024} KB, {b / 1024} KB, {c / 1024} KB, {d / 1024} KB";
    }

    static long Settled() { for (int i = 0; i < 3; i++) GC.Collect(); return GC.GetTotalMemory(true); }

    // A started, joined thread with an empty body, kept referenced: what one finished thread costs to hold.
    static string BytesPerThread()
    {
        const int M = 10_000;
        Action body = static () => { };
        long before = Settled();
        var held = new VThread[M];
        for (int i = 0; i < M; i++) { var t = new VThread(body); t.Start(); t.Join(); held[i] = t; }
        long after = Settled();
        GC.KeepAlive(held);
        return ((after - before - (long)M * IntPtr.Size) / M).ToString() + " bytes";
    }

    // 10,000 outstanding pooled forks, all joined: the pool keeps every task object afterwards (it never shrinks).
    static string PoolAfterBurst()
    {
        const int M = 10_000;
        long before = Settled();
        Burst(M);
        long after = Settled();
        Burst(M); // a second burst reuses the pool and allocates nothing new
        long again = Settled();
        return $"retained {(after - before) / 1024} KB after the first burst, {(again - before) / 1024} KB after the second";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Burst(int m)
    {
        var fs = new VFuture<int>[m];
        for (int i = 0; i < m; i++) fs[i] = VTasks.ForkOnce(static () => 1);
        int sum = 0;
        for (int i = 0; i < m; i++) sum += fs[i].Result;
        GC.KeepAlive(sum);
    }
}
