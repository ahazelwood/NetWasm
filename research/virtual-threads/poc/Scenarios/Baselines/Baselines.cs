using System.Runtime.CompilerServices;

namespace Scenarios;

// Baselines that use no virtual-thread library: today's primitives on each platform.
public static class Baselines
{
    public static IScenario[] All =>
    [
        new CallEmpty(),
        new LockBuiltin(),
        new LockSystemThreadingLock(),
        new SemaphoreSlimUncontended(),
        new SemaphoreSlimWaitAsync(),
        new AwaitCompleted(),
        new TaskYield(),
        new TaskRunAwait(),
        new TaskRunWhenAll(),
        new TcsHandoff(),
        new OsThreadStartJoin(),
        new TaskRunResult(),
        new MresSlimHandoff(),
    ];
}

abstract class Baseline : IScenario
{
    public abstract string Group { get; }
    public abstract string Name { get; }
    public virtual int OperationsPerRun => 1000;
    public virtual void Setup() { }
    public abstract ValueTask RunAsync();
}

sealed class CallEmpty : Baseline
{
    public override string Group => "call";
    public override string Name => "call/empty";

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Empty() { }

    public override ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) Empty();
        return default;
    }
}

sealed class LockBuiltin : Baseline
{
    public override string Group => "lock";
    public override string Name => "lock/builtin-uncontended";
    readonly object _gate = new();

    public override ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) { lock (_gate) { } }
        return default;
    }
}

sealed class LockSystemThreadingLock : Baseline
{
    public override string Group => "lock";
    public override string Name => "lock/system-threading-lock";
    readonly Lock _gate = new();

    public override ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) { using (_gate.EnterScope()) { } }
        return default;
    }
}

sealed class SemaphoreSlimUncontended : Baseline
{
    public override string Group => "semaphore";
    public override string Name => "semaphore/slim-uncontended";
    readonly SemaphoreSlim _sem = new(1, 1);

    public override ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) { _sem.Wait(); _sem.Release(); }
        return default;
    }
}

sealed class SemaphoreSlimWaitAsync : Baseline
{
    public override string Group => "semaphore";
    public override string Name => "semaphore/slim-waitasync";
    readonly SemaphoreSlim _sem = new(1, 1);

    public override async ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) { await _sem.WaitAsync(); _sem.Release(); }
    }
}

sealed class AwaitCompleted : Baseline
{
    public override string Group => "async";
    public override string Name => "async/await-completed";

    static async ValueTask<int> Inner(int x) => await new ValueTask<int>(x);

    public override async ValueTask RunAsync()
    {
        int sum = 0;
        for (int i = 0; i < OperationsPerRun; i++) sum += await Inner(i);
        GC.KeepAlive(sum.ToString());
    }
}

sealed class TaskYield : Baseline
{
    public override string Group => "async";
    public override string Name => "async/task-yield";
    public override int OperationsPerRun => 100;

    public override async ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) await Task.Yield();
    }
}

sealed class TaskRunAwait : Baseline
{
    public override string Group => "start-join";
    public override string Name => "start-join/task-run-await";
    public override int OperationsPerRun => 100;

    public override async ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++) await Task.Run(() => { });
    }
}

sealed class TaskRunWhenAll : Baseline
{
    public override string Group => "fork-join";
    public override string Name => "fork-join/task-run-whenall-1000";

    public override async ValueTask RunAsync()
    {
        var tasks = new Task<int>[1000];
        for (int i = 0; i < tasks.Length; i++) { int v = i; tasks[i] = Task.Run(() => v); }
        await Task.WhenAll(tasks);
    }
}

sealed class TcsHandoff : Baseline
{
    public override string Group => "handoff";
    public override string Name => "handoff/tcs";
    public override int OperationsPerRun => 100;

    public override async ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(static s => ((TaskCompletionSource<int>)s!).SetResult(1), tcs);
            await tcs.Task;
        }
    }
}

// Today's blocking APIs: expected to work on desktop and throw PlatformNotSupportedException on NetWasm.

sealed class OsThreadStartJoin : Baseline
{
    public override string Group => "start-join";
    public override string Name => "start-join/os-thread";
    public override int OperationsPerRun => 20;

    public override ValueTask RunAsync()
    {
        for (int i = 0; i < OperationsPerRun; i++)
        {
            var t = new Thread(() => { });
            t.Start();
            t.Join();
        }
        return default;
    }
}

sealed class TaskRunResult : Baseline
{
    public override string Group => "fork-join";
    public override string Name => "fork-join/task-run-result-1000";

    public override ValueTask RunAsync()
    {
        var tasks = new Task<int>[1000];
        for (int i = 0; i < tasks.Length; i++) { int v = i; tasks[i] = Task.Run(() => v); }
        long sum = 0;
        for (int i = 0; i < tasks.Length; i++) sum += tasks[i].Result;
        GC.KeepAlive(sum.ToString());
        return default;
    }
}

sealed class MresSlimHandoff : Baseline
{
    public override string Group => "handoff";
    public override string Name => "handoff/mres-slim";
    public override int OperationsPerRun => 100;

    public override ValueTask RunAsync()
    {
        using var mre = new ManualResetEventSlim(false);
        for (int i = 0; i < OperationsPerRun; i++)
        {
            mre.Reset();
            ThreadPool.QueueUserWorkItem(static s => ((ManualResetEventSlim)s!).Set(), mre);
            mre.Wait();
        }
        return default;
    }
}
