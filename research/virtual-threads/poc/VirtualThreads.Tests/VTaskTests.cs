using VirtualThreads;
using Xunit;

namespace VirtualThreads.Tests;

public sealed class VTaskTests : IDisposable
{
    public VTaskTests() => VScheduler.Reset();

    public void Dispose()
    {
        VScheduler.ElideContextRun = true;
        VScheduler.Reset();
    }

    [Fact]
    public void ForkIsLazyAndResultRunsInline()
    {
        int ran = 0;
        var t = VTasks.Fork(() => ++ran);
        Assert.Equal(0, ran);
        Assert.Equal(1, VScheduler.PendingCount);
        Assert.Equal(1, t.Result);
        Assert.Equal(1, t.Result); // runs once
        Assert.Equal(1, ran);
        Assert.Equal(0, VScheduler.PendingCount);
        Assert.Equal(0, VScheduler.NestingDepth);
    }

    [Fact]
    public void ResultRunsOnlyTheJoinedTaskAndKeepsCurrentIdentity()
    {
        var log = new List<int>();
        var ids = new List<int>();
        var tasks = new VTask<int>[3];
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            tasks[i] = VTasks.Fork(() => { log.Add(n); ids.Add(VScheduler.Current.ManagedThreadId); return n; });
        }
        Assert.Equal(2, tasks[2].Result);
        Assert.Equal(new[] { 2 }, log);
        Assert.Equal(new[] { 1 }, ids); // the root's identity
        VScheduler.RunUntilIdle();      // never-joined work still runs from the queue
        Assert.Equal(new[] { 2, 0, 1 }, log);
    }

    [Fact]
    public void BlockingRunsUnjoinedForks()
    {
        bool ran = false;
        VTasks.Fork(() => ran = true);
        var e = new VManualResetEvent();
        VTasks.Fork(() => e.Set());
        e.Wait();
        Assert.True(ran); // FIFO: the first fork ran before the one that sets the event
    }

    [Fact]
    public void ExceptionIsRethrownUnwrapped()
    {
        var t = VTasks.Fork<int>(() => throw new FormatException("boom"));
        Assert.Throws<FormatException>(() => t.Result);
        Assert.Throws<FormatException>(() => t.Result);
        var a = VTasks.Fork(() => throw new ArgumentException("a"));
        Assert.Throws<ArgumentException>(() => a.Wait());
    }

    [Fact]
    public void NestedForksAndSelfWaitDeadlock()
    {
        var outer = VTasks.Fork(() => VTasks.Fork(() => 20).Result + 1);
        Assert.Equal(21, outer.Result);

        VTask<int>? self = null;
        self = VTasks.Fork(() => self!.Result);
        Assert.Throws<VDeadlockException>(() => self.Result);
    }

    [Fact]
    public void AsyncLocalFlowsIntoFork()
    {
        var local = new AsyncLocal<string?>();
        local.Value = "at-fork";
        var t = VTasks.Fork(() => local.Value);
        local.Value = "at-join";
        Assert.Equal("at-fork", t.Result);
        Assert.Equal("at-join", local.Value);
    }
}

public sealed class MonitorKeyTests : IDisposable
{
    public MonitorKeyTests() => VScheduler.Reset();

    public void Dispose() => VScheduler.Reset();

    private sealed class Key : IVLockable
    {
        public VMonitorState? MonitorState { get; set; }
    }

    [Fact]
    public void LockableKeysKeepStateInTheirOwnFieldAndStayDistinct()
    {
        var a = new Key();
        var b = new Key();
        VMonitor.Enter(a);
        Assert.NotNull(a.MonitorState);
        Assert.Null(b.MonitorState);
        Assert.True(VMonitor.IsEntered(a));
        Assert.False(VMonitor.IsEntered(b));
        VMonitor.Enter(b);
        VMonitor.Exit(b);
        VMonitor.Exit(a);
        Assert.False(VMonitor.IsEntered(a));
    }

    [Fact]
    public void CacheDoesNotMixUpAlternatingKeysAndCanBeCleared()
    {
        var x = new object();
        var y = new object();
        VMonitor.Enter(x);
        Assert.False(VMonitor.IsEntered(y));
        VMonitor.Enter(y);
        Assert.True(VMonitor.IsEntered(x));
        VMonitor.Exit(y);
        VMonitor.ClearCache();
        Assert.True(VMonitor.IsEntered(x));
        VMonitor.Exit(x);
    }
}
