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

public sealed class VFutureTests : IDisposable
{
    public VFutureTests() => VScheduler.Reset();

    public void Dispose() => VScheduler.Reset();

    [Fact]
    public void FutureIsLazyJoinsOnceAndRecyclesItsTask()
    {
        int ran = 0;
        var f = VTasks.ForkOnce(() => ++ran);
        Assert.Equal(0, ran);
        Assert.True(f.IsValid);
        Assert.Equal(1, f.Result);
        Assert.False(f.IsValid);
        Assert.Throws<InvalidOperationException>(() => f.Result);
        Assert.Throws<InvalidOperationException>(() => default(VFuture<int>).Result);
        Assert.Equal(0, VScheduler.PendingCount);

        var g = VTasks.ForkOnce(() => 5); // reuses the pooled task, with a new generation
        Assert.Equal(5, g.Result);
        Assert.False(f.IsValid);
    }

    [Fact]
    public void FutureExceptionIsRethrownAndTaskStillRecycled()
    {
        var f = VTasks.ForkOnce<int>(() => throw new FormatException("x"));
        Assert.Throws<FormatException>(() => f.Result);
        var g = VTasks.ForkOnce(() => 3);
        Assert.Equal(3, g.Result);
    }

    [Fact]
    public void UnjoinedFutureStillRunsFromTheQueueAndManyFuturesWork()
    {
        int ran = 0;
        VTasks.ForkOnce(() => ++ran);
        var e = new VManualResetEvent();
        VTasks.Fork(() => e.Set());
        e.Wait();
        Assert.Equal(1, ran);
        var fs = new VFuture<int>[100];
        for (int i = 0; i < fs.Length; i++) { int n = i; fs[i] = VTasks.ForkOnce(() => n); }
        int sum = 0;
        for (int i = fs.Length - 1; i >= 0; i--) sum += fs[i].Result;
        Assert.Equal(4950, sum);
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
    public void PulseSkipsWaitersThatGaveUpAndIsNotRemembered()
    {
        var o = new object();
        VMonitor.Enter(o);
        Assert.False(VMonitor.Wait(o, 1)); // ticket 0 gives up
        VMonitor.Pulse(o);                  // must not be banked for later waiters
        Assert.False(VMonitor.Wait(o, 1));
        VMonitor.PulseAll(o);
        Assert.False(VMonitor.Wait(o, 1));
        VMonitor.Exit(o);
    }

    [Fact]
    public void PulseWakesTheWaiterEvenAfterAnEarlierOneTimedOut()
    {
        var o = new object();
        bool ready = false;
        VMonitor.Enter(o);
        Assert.False(VMonitor.Wait(o, 1));
        new VThread(() => { VMonitor.Enter(o); ready = true; VMonitor.Pulse(o); VMonitor.Exit(o); }).Start();
        while (!ready) VMonitor.Wait(o);
        VMonitor.Exit(o);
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

public sealed class ReviewFixTests : IDisposable
{
    public ReviewFixTests() => VScheduler.Reset();

    public void Dispose() => VScheduler.Reset();

    [Fact]
    public void JoinOnAnItemDroppedByResetFailsCleanlyAndKeepsTheQueueConsistent()
    {
        var t1 = new VThread(() => { });
        t1.Start();
        VScheduler.Reset();
        Assert.Throws<InvalidOperationException>(() => t1.Join()); // back to "not started"
        Assert.Equal(0, VScheduler.PendingCount);
        Assert.Throws<VDeadlockException>(() => new VManualResetEvent().Wait()); // no hang
    }

    [Fact]
    public void AUserTaskWithAThreadAsStateDoesNotTakeOverThatThread()
    {
        int bodyRuns = 0;
        var victim = new VThread(() => bodyRuns++);
        victim.Start();
        var task = Task.Factory.StartNew(_ => 1, victim, CancellationToken.None, TaskCreationOptions.None, VTaskScheduler.Instance);
        Assert.Equal(1, VTasks.Result(task));
        victim.Join();
        Assert.Equal(1, bodyRuns);   // the thread's own body ran exactly once; the task did not hijack it
        Assert.True(victim.IsCompleted);
    }

    [Fact]
    public void MonitorWaitStillOwnsTheLockWhenItThrows()
    {
        var o = new object();
        VMonitor.Enter(o);
        Assert.Throws<VDeadlockException>(() => VMonitor.Wait(o));
        Assert.True(VMonitor.IsEntered(o));
        VMonitor.Exit(o);
    }

    [Fact]
    public void NullMonitorKeyThrowsArgumentNullEvenWithAColdCache()
    {
        VMonitor.ClearCache();
        Assert.Throws<ArgumentNullException>(() => VMonitor.Enter(null!));
    }

    [Fact]
    public void ZeroTimeoutOnlyLooksAndRunsNothing()
    {
        int ran = 0;
        var t = new VThread(() => ran++);
        t.Start();
        Assert.False(t.Join(0));
        var e = new VManualResetEvent();
        Assert.False(e.Wait(0));
        Assert.False(new VSemaphore(0).Wait(0));
        Assert.False(new VAutoResetEvent().Wait(0));
        var o = new object();
        VMonitor.Enter(o);
        Assert.False(VMonitor.Wait(o, 0));
        VMonitor.Exit(o);
        Assert.Equal(0, ran);
        Assert.True(t.Join(1)); // a non-zero timeout may run queued work
        Assert.Equal(1, ran);
        Assert.True(t.Join(0)); // and a finished thread is joined at once
    }

    [Fact]
    public void WaitInfoOfAnOuterWaitSurvivesANestedBlock()
    {
        string? during = null;
        var e = new VManualResetEvent();
        VTasks.Fork(() =>
        {
            // runs under the root's identity while the root waits on e
            Assert.False(new VManualResetEvent().Wait(1));
            during = VScheduler.Dump();
            e.Set();
        });
        e.Wait();
        Assert.Contains("VManualResetEvent.Wait", during);
    }
}

public sealed class AbandonedLockTests : IDisposable
{
    public AbandonedLockTests() => VScheduler.Reset();

    public void Dispose() => VScheduler.Reset();

    [Fact]
    public void LockLeftByAFinishedThreadIsReclaimed()
    {
        var l = new VLock();
        var t = new VThread(() => l.Enter()); // never exits
        t.Start();
        t.Join();
        Assert.True(l.TryEnter());
        l.Exit();
        var t2 = new VThread(() => l.Enter());
        t2.Start();
        t2.Join();
        l.Enter(); // contended path, owner finished
        l.Exit();
    }
}
