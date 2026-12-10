// Repro for the NetWasm issue: Task.Run(...).Result in code that never yields to the host loop keeps every finished
// task (and its closure) alive until the loop next turns, and later allocation slows down.
using System.Diagnostics;
using System.Runtime.CompilerServices;

static class TaskRunLeak
{
    public static void Run()
    {
        const int N = 100_000;
        var weak = new WeakReference[1000];
        long before = Settled();
        Fill(weak);
        Console.WriteLine($"leak.alive-after-gc = {Alive(weak)} of {weak.Length}");
        for (int round = 1; round <= 5; round++)
        {
            var sw = Stopwatch.StartNew();
            long sum = Loop(N);
            sw.Stop();
            long now = Settled();
            Console.WriteLine($"leak.round{round} = {sw.Elapsed.TotalMilliseconds * 1e6 / N:F0} ns/iteration, heap after GC {(now - before) / 1024} KB, check {sum}");
        }
    }

    static long Settled() { for (int i = 0; i < 3; i++) GC.Collect(); return GC.GetTotalMemory(true); }

    static int Alive(WeakReference[] w) { Settled(); int n = 0; foreach (var r in w) if (r.IsAlive) n++; return n; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Fill(WeakReference[] w)
    {
        for (int i = 0; i < w.Length; i++) { int v = i; var t = Task.Run(() => v); w[i] = new WeakReference(t); _ = t.Result; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Loop(int n)
    {
        long sum = 0;
        for (int i = 0; i < n; i++) { int v = i; sum += Task.Run(() => v).Result; }
        return sum;
    }
}
