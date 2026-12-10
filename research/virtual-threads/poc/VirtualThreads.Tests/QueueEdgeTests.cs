using VirtualThreads;
using Xunit;

namespace VirtualThreads.Tests;

// Edge cases for the intrusive run queue: removal from the head, middle and tail, reuse after Reset, and exceptions.
public class QueueEdgeTests : IDisposable
{
    public QueueEdgeTests() => VScheduler.Reset();
    public void Dispose() => VScheduler.Reset();

    private static VThread Mk(List<int> log, int id)
    {
        var t = new VThread(() => log.Add(id));
        t.Start();
        return t;
    }

    [Fact]
    public void JoinMiddleHeadAndTailLeavesRestInFifoOrder()
    {
        var log = new List<int>();
        var t = Enumerable.Range(0, 5).Select(i => Mk(log, i)).ToArray();
        t[2].Join(); // middle
        t[0].Join(); // head
        t[4].Join(); // tail
        Assert.Equal(new[] { 2, 0, 4 }, log);
        Assert.Equal(2, VScheduler.PendingCount);
        VScheduler.RunUntilIdle();
        Assert.Equal(new[] { 2, 0, 4, 1, 3 }, log);
        Assert.Equal(0, VScheduler.PendingCount);
    }

    [Fact]
    public void QueueIsReusableAfterBeingEmptied()
    {
        var log = new List<int>();
        for (int round = 0; round < 3; round++)
        {
            var a = Mk(log, 1);
            var b = Mk(log, 2);
            b.Join();
            a.Join();
        }
        Assert.Equal(new[] { 2, 1, 2, 1, 2, 1 }, log);
        Assert.Equal(0, VScheduler.PendingCount);
    }

    [Fact]
    public void ResetDropsQueuedItemsAndTheyCanNotBeJoined()
    {
        var log = new List<int>();
        var a = Mk(log, 1);
        var b = Mk(log, 2);
        VScheduler.Reset();
        Assert.Equal(0, VScheduler.PendingCount);
        Assert.Throws<InvalidOperationException>(() => a.Join()); // back to "not started"
        VScheduler.RunUntilIdle();
        Assert.Empty(log);
        // The dropped items can be started again and still work.
        b.Start();
        b.Join();
        Assert.Equal(new[] { 2 }, log);
    }

    [Fact]
    public void ThreadStartingThreadsKeepsOrder()
    {
        var log = new List<int>();
        var outer = new VThread(() =>
        {
            log.Add(1);
            var inner = Mk(log, 3);
            log.Add(2);
            inner.Join();
        });
        outer.Start();
        var other = Mk(log, 9);
        outer.Join();
        other.Join();
        Assert.Equal(new[] { 1, 2, 3, 9 }, log);
    }

    [Fact]
    public void ThrowingBodyDoesNotCorruptQueue()
    {
        var log = new List<int>();
        var bad = new VThread(() => throw new InvalidOperationException("boom"));
        bad.Start();
        var good = Mk(log, 1);
        Assert.Throws<VThreadException>(() => bad.Join());
        good.Join();
        Assert.Equal(new[] { 1 }, log);
        Assert.Equal(0, VScheduler.PendingCount);
    }

    [Fact]
    public void JoinOfRunningOrCompletedItemDoesNotTouchQueue()
    {
        var log = new List<int>();
        var a = Mk(log, 1);
        var b = Mk(log, 2);
        a.Join();
        a.Join(); // already completed: a no-op
        Assert.Equal(1, VScheduler.PendingCount);
        b.Join();
        Assert.Equal(0, VScheduler.PendingCount);
    }

    [Fact]
    public void DeadlockIsReportedWhenQueueIsEmpty()
    {
        var m = new VManualResetEvent(false);
        var t = new VThread(() => m.Wait());
        t.Start();
        Assert.Throws<VThreadException>(() => t.Join());
    }

    [Fact]
    public void ManyItemsAcrossRemovals()
    {
        var log = new List<int>();
        var ts = Enumerable.Range(0, 1000).Select(i => Mk(log, i)).ToArray();
        for (int i = 0; i < 1000; i += 3) ts[i].Join();
        Assert.Equal(1000 - 334, VScheduler.PendingCount);
        VScheduler.RunUntilIdle();
        Assert.Equal(1000, log.Count);
        Assert.Equal(1000, log.Distinct().Count());
        // Non-multiples of three ran in FIFO order after the joined ones.
        Assert.Equal(Enumerable.Range(0, 1000).Where(i => i % 3 != 0), log.Skip(334));
    }
}
