namespace VirtualThreads;

/// <summary>
/// A <see cref="TaskScheduler"/> whose queue is <see cref="VScheduler"/>'s run queue. Each queued task becomes a
/// virtual thread that runs the task nested when some thread blocks. Tasks never run inline and never on a pool thread.
/// </summary>
public sealed class VTaskScheduler : TaskScheduler
{
    public static VTaskScheduler Instance { get; } = new VTaskScheduler();

    private VTaskScheduler() { }

    public override int MaximumConcurrencyLevel => 1;

    protected override void QueueTask(Task task)
    {
        if (task.AsyncState is VThread { IsUnattachedTaskItem: true } item)
        {
            item.AttachTask(task, this);
            VScheduler.Enqueue(item);
        }
        else
        {
            VScheduler.Enqueue(new VThread(task, this));
        }
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks() => Array.Empty<Task>();

    internal void RunTask(Task task) => TryExecuteTask(task);
}

