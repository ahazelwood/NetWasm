using Scenarios;
using VirtualThreads;
using Xunit;

// The scheduler is process-wide static state; run everything serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace VirtualThreads.Tests;

public class VirtualThreadTests : IDisposable
{
    public VirtualThreadTests() => VScheduler.Reset();

    public void Dispose()
    {
        VScheduler.TargetedJoin = true;
        VScheduler.Reset();
    }

    private static T Inner<T>(Exception e) where T : Exception
    {
        for (Exception? x = e; x != null; x = x.InnerException)
            if (x is T t) return t;
        throw new Xunit.Sdk.XunitException("No " + typeof(T).Name + " in " + e);
    }

    [Fact]
    public void ForkJoinWithVTasks()
    {
        var tasks = new Task<int>[50];
        for (int i = 0; i < tasks.Length; i++)
        {
            int n = i;
            tasks[i] = VTasks.Run(() => n * 2);
        }
        Assert.Equal(50, VScheduler.PendingCount);
        int sum = 0;
        foreach (var t in tasks) sum += VTasks.Result(t);
        Assert.Equal(2450, sum);

        var a = VTasks.Run(() => { });
        var b = VTasks.Run(() => { });
        VTasks.WaitAll(a, b);
        Assert.True(a.IsCompleted && b.IsCompleted);
    }

    [Fact]
    public void TaskExceptionSurfacesUnwrapped()
    {
        var t = VTasks.Run<int>(() => throw new FormatException("boom"));
        Assert.Throws<FormatException>(() => VTasks.Result(t));
    }

    [Fact]
    public void StartDoesNotRunBodyAndJoinRunsInFifoOrder()
    {
        VScheduler.TargetedJoin = false;
        var log = new List<int>();
        var threads = new VThread[3];
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            threads[i] = new VThread(() => log.Add(n));
            threads[i].Start();
        }
        Assert.Empty(log);
        Assert.True(threads[0].IsAlive);
        threads[2].Join(); // runs 0, 1, 2 in queue order
        Assert.Equal(new[] { 0, 1, 2 }, log);
        Assert.False(threads[0].IsAlive);
        threads[0].Join();
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void TargetedJoinRunsOnlyTheJoinedThreadAndLeavesTheRestQueued()
    {
        var log = new List<int>();
        var threads = new VThread[4];
        for (int i = 0; i < 4; i++)
        {
            int n = i;
            threads[i] = new VThread(() => log.Add(n));
            threads[i].Start();
        }
        threads[2].Join();
        Assert.Equal(new[] { 2 }, log);
        Assert.Equal(3, VScheduler.PendingCount);
        threads[3].Join();
        Assert.Equal(new[] { 2, 3 }, log);
        Assert.Equal(2, VScheduler.PendingCount);
        VScheduler.RunUntilIdle(); // skips the freed slots, runs 0 and 1 in order
        Assert.Equal(new[] { 2, 3, 0, 1 }, log);
        Assert.Equal(0, VScheduler.PendingCount);
    }

    [Fact]
    public void TargetedWaitOnTaskRunsOnlyThatTask()
    {
        var log = new List<int>();
        var tasks = new Task[3];
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            tasks[i] = VTasks.Run(() => log.Add(n));
        }
        VTasks.Wait(tasks[2]);
        Assert.Equal(new[] { 2 }, log);
        VTasks.WaitAll(tasks);
        Assert.Equal(new[] { 2, 0, 1 }, log);
    }

    [Fact]
    public void QueueSurvivesManyDirectRunsAndMiddleRemovals()
    {
        var ran = new int[200];
        var threads = new VThread[200];
        for (int i = 0; i < 200; i++)
        {
            int n = i;
            threads[i] = new VThread(() => ran[n]++);
            threads[i].Start();
        }
        for (int i = 0; i < 200; i += 3) threads[i].Join();           // middle and head removals
        for (int i = 199; i >= 0; i -= 7) threads[i].Join();          // tail removals
        VScheduler.RunUntilIdle();
        Assert.All(ran, c => Assert.Equal(1, c));
        Assert.Equal(0, VScheduler.PendingCount);
    }

    [Fact]
    public void StartTwiceAndJoinUnstartedThrow()
    {
        var t = new VThread(() => { });
        Assert.Throws<InvalidOperationException>(() => t.Join());
        t.Start();
        Assert.Throws<InvalidOperationException>(() => t.Start());
        t.Join();
        Assert.Equal(1, VScheduler.Current.ManagedThreadId);
        Assert.True(t.ManagedThreadId > 1);
    }

    [Fact]
    public void CurrentIsNestedThreadWhileRunning()
    {
        VThread? seen = null;
        var t = new VThread(() => seen = VScheduler.Current) { Name = "worker" };
        t.Start();
        t.Join();
        Assert.Same(t, seen);
        Assert.Equal(1, VScheduler.Current.ManagedThreadId);
        Assert.Equal(0, VScheduler.NestingDepth);
    }

    [Fact]
    public void OneWayWaitPulseProducerConsumer()
    {
        var gate = new object();
        bool ready = false;
        int received = 0;
        var producer = new VThread(() =>
        {
            VMonitor.Enter(gate);
            received = 42;
            ready = true;
            VMonitor.Pulse(gate);
            VMonitor.Exit(gate);
        });

        VMonitor.Enter(gate);
        VMonitor.Enter(gate); // recursion 2, restored after Wait
        producer.Start();
        while (!ready) VMonitor.Wait(gate);
        Assert.Equal(42, received);
        Assert.True(VMonitor.IsEntered(gate));
        VMonitor.Exit(gate);
        VMonitor.Exit(gate);
        Assert.False(VMonitor.IsEntered(gate));
    }

    [Fact]
    public void MonitorWaitWithoutLockThrows()
    {
        Assert.Throws<SynchronizationLockException>(() => VMonitor.Wait(new object()));
        Assert.Throws<SynchronizationLockException>(() => VMonitor.Pulse(new object()));
    }

    [Fact]
    public void MonitorWaitTimeoutReturnsFalseWhenNothingRunnable()
    {
        var o = new object();
        VMonitor.Enter(o);
        Assert.False(VMonitor.Wait(o, 100));
        Assert.True(VMonitor.IsEntered(o));
        VMonitor.Exit(o);
    }

    [Fact]
    public void PingPongThrowsDeadlock()
    {
        var ping = new VManualResetEvent();
        var pong = new VManualResetEvent();
        var a = new VThread(() =>
        {
            ping.Set();
            pong.Wait(); // only the root, lower on the stack, would set this
        });
        a.Start();
        ping.Wait();
        pong.Set(); // too late: a already failed
        var ex = Assert.Throws<VThreadException>(() => a.Join());
        var dead = Inner<VDeadlockException>(ex);
        Assert.Contains("VManualResetEvent.Wait", dead.Message);
        Assert.Contains("#1 'root'", dead.Message);
    }

    [Fact]
    public void RootBlockingOnNothingThrowsDeadlock()
    {
        var e = new VManualResetEvent();
        Assert.Throws<VDeadlockException>(() => e.Wait());
        Assert.False(e.Wait(10));
        Assert.Throws<VDeadlockException>(() => VScheduler.BlockUntil(() => false, "never"));
    }

    [Fact]
    public void LockOwnershipAndReentry()
    {
        var l = new VLock();
        l.Enter();
        l.Enter();
        Assert.Equal(2, l.RecursionCount);
        Assert.True(l.TryEnter());
        l.Exit(); l.Exit(); l.Exit();
        Assert.Null(l.Owner);

        using (l.EnterScope())
        {
            Assert.Same(VScheduler.Current, l.Owner);
        }
        Assert.Null(l.Owner);
        Assert.Throws<SynchronizationLockException>(() => l.Exit());
    }

    [Fact]
    public void EnteringLockHeldByAnotherThreadDeadlocks()
    {
        var l = new VLock();
        bool tryResult = true;
        var t = new VThread(() =>
        {
            tryResult = l.TryEnter();
            l.Enter(); // root owns it and is lower on the stack
        });
        l.Enter();
        t.Start();
        var ex = Assert.Throws<VThreadException>(() => t.Join());
        Assert.False(tryResult);
        Assert.Contains("VLock.Enter", Inner<VDeadlockException>(ex).Message);
        l.Exit();
    }

    [Fact]
    public void NestingLimitIsEnforced()
    {
        VScheduler.MaxNestingDepth = 10;
        int reached = 0;
        Action<object?>? body = null;
        body = o =>
        {
            reached = (int)o!;
            var t = new VThread(body!);
            t.Start(reached + 1);
            t.Join();
        };
        var first = new VThread(body);
        first.Start(1);
        var ex = Assert.Throws<VThreadException>(() => first.Join());
        Inner<VNestingLimitException>(ex);
        Assert.Equal(10, reached);
        Assert.Equal(0, VScheduler.NestingDepth);
    }

    [Fact]
    public void AsyncLocalFlowsIntoThread()
    {
        var local = new AsyncLocal<string?>();
        local.Value = "from-root";
        string? seen = null;
        var t = new VThread(() =>
        {
            seen = local.Value;
            local.Value = "changed-in-thread";
        });
        t.Start();
        local.Value = "after-start"; // start captured the earlier value
        t.Join();
        Assert.Equal("from-root", seen);
        Assert.Equal("after-start", local.Value);
    }

    [Fact]
    public void ExceptionPropagatesThroughJoin()
    {
        var t = new VThread(() => throw new ArgumentException("bad"));
        t.Start();
        var ex = Assert.Throws<VThreadException>(() => t.Join());
        Assert.IsType<ArgumentException>(ex.InnerException);
        Assert.False(t.IsAlive);
        Assert.Throws<VThreadException>(() => t.Join()); // still faulted
    }

    [Fact]
    public void SemaphoreEventsAndCountdown()
    {
        var s = new VSemaphore(0, 2);
        new VThread(() => s.Release()).Start();
        s.Wait();
        Assert.Equal(0, s.CurrentCount);
        s.Release(2);
        Assert.Throws<SemaphoreFullException>(() => s.Release());

        var auto = new VAutoResetEvent();
        new VThread(() => auto.Set()).Start();
        auto.Wait();
        Assert.False(auto.IsSet);

        var cd = new VCountdownEvent(3);
        for (int i = 0; i < 3; i++) new VThread(() => cd.Signal()).Start();
        cd.Wait();
        Assert.True(cd.IsSet);
    }

    [Fact]
    public void ParameterizedThreadReceivesArgument()
    {
        object? got = null;
        var t = new VThread(o => got = o);
        t.Start("arg");
        t.Join();
        Assert.Equal("arg", got);
    }

    [Fact]
    public void ScenariosSmokeRun()
    {
        // Deep chains need stack: run on a thread with a large stack (desktop test only).
        Exception? failure = null;
        var runner = new Thread(() =>
        {
            try
            {
                foreach (var sc in VirtualThreadScenarios.All)
                {
                    sc.Setup();
                    sc.RunAsync().AsTask().GetAwaiter().GetResult();
                    sc.RunAsync().AsTask().GetAwaiter().GetResult();
                    Assert.Equal(0, VScheduler.PendingCount);
                    Assert.Equal(sc.Name.Substring(0, sc.Name.IndexOf('/')), sc.Group);
                }
            }
            catch (Exception e) { failure = e; }
        }, 64 * 1024 * 1024);
        runner.Start();
        runner.Join();
        Assert.Null(failure);
        Assert.True(VirtualThreadScenarios.All.Length >= 9);
    }
}

public class ContextElisionTests : IDisposable
{
    public ContextElisionTests() => VScheduler.Reset();

    public void Dispose()
    {
        VScheduler.ElideContextRun = true;
        VScheduler.Reset();
    }

    [Fact]
    public void AsyncLocalWriteIsUndoneOnlyOnTheStrictPath()
    {
        var local = new AsyncLocal<string?>();
        local.Value = "root";

        VScheduler.ElideContextRun = false;
        var strict = new VThread(() => local.Value = "from-thread");
        strict.Start();
        strict.Join();
        Assert.Equal("root", local.Value);

        VScheduler.ElideContextRun = true;
        var fast = new VThread(() => local.Value = "from-thread");
        fast.Start();
        fast.Join();
        Assert.Equal("from-thread", local.Value); // documented cost of the fast path
    }
}
