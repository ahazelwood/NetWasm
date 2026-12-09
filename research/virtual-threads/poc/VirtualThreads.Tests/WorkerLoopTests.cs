using VirtualThreads;
using Xunit;

namespace VirtualThreads.Tests;

// The most common real use of a dedicated thread: a long-lived worker that takes items from a queue forever.
// Nested execution can run the worker once, but the worker then blocks on top of the producer's stack, and the
// producer can't resume until the worker returns, which it never does. Today the worker dies after one item.
public sealed class WorkerLoopTests : IDisposable
{
    public WorkerLoopTests() => VScheduler.Reset();

    public void Dispose() => VScheduler.Reset();

    [Fact]
    public void LongLivedWorkerLoopDeadlocks()
    {
        var queue = new Queue<int>();
        var gate = new object();
        var done = new VManualResetEvent(false);
        int processed = 0;

        var worker = new VThread(() =>
        {
            while (true)
            {
                VMonitor.Enter(gate);
                while (queue.Count == 0) VMonitor.Wait(gate);
                queue.Dequeue();
                VMonitor.Exit(gate);
                processed++;
                done.Set();
            }
        });
        worker.Start();

        // First item: the producer waits, the worker runs nested, processes it and signals, then blocks waiting for
        // the next item on top of the producer. Nothing is left to run, so the deadlock is raised inside the worker,
        // which ends it. The producer's wait returns normally: the failure is silent.
        VMonitor.Enter(gate);
        queue.Enqueue(1);
        VMonitor.PulseAll(gate);
        VMonitor.Exit(gate);
        done.Wait();
        Assert.Equal(1, processed);
        Assert.False(worker.IsAlive);
        var ended = Assert.Throws<VThreadException>(() => worker.Join());
        Assert.IsType<VDeadlockException>(ended.InnerException);

        // Second item: no worker is left, so the producer's wait deadlocks.
        done.Reset();
        VMonitor.Enter(gate);
        queue.Enqueue(2);
        VMonitor.PulseAll(gate);
        VMonitor.Exit(gate);
        Assert.Throws<VDeadlockException>(() => done.Wait());
        Assert.Equal(1, processed);
    }
}
