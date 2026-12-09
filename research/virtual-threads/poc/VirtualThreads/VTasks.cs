namespace VirtualThreads;

/// <summary>
/// Task helpers over <see cref="VTaskScheduler"/>. <see cref="Wait(Task)"/> and friends block via
/// <see cref="VScheduler.BlockUntil(Func{object?, bool}, object?, string)"/> and only then touch the result, so they never
/// call a real blocking API.
///
/// Limitation: the scheduler can only run tasks queued to <see cref="VTaskScheduler"/>. Tasks on the default scheduler
/// (<c>Task.Run</c>, async continuations, timers) cannot be drained from C#; waiting on one that is not complete ends in
/// <see cref="VDeadlockException"/>. A CoreLib-level version could drain the thread pool queue and continuations too.
///
/// Exceptions surface as with <c>await</c>: the original exception, not an <see cref="AggregateException"/>.
/// </summary>
public static class VTasks
{
    private readonly struct TaskCompletedCondition : IVCondition
    {
        private readonly Task _t;
        public TaskCompletedCondition(Task t) => _t = t;
        public bool IsTrue => _t.IsCompleted;
        public object? Target => _t;
    }


    private static readonly Action<object?> s_invokeAction = static s => ((Action)((VThread)s!).TaskFunction!)();

    private static class Invoker<T>
    {
        public static readonly Func<object?, T> Call = static s => ((Func<T>)((VThread)s!).TaskFunction!)();
    }

    // A queued task is run directly rather than after everything queued before it (see VScheduler.TargetedJoin).
    private static void Await(Task task, string reason)
    {
        if (task.IsCompleted) return;
        if (VScheduler.TargetedJoin && task.AsyncState is VThread item && item.IsItemOf(task)) VScheduler.RunNow(item);
        if (!task.IsCompleted) VScheduler.BlockUntil(new TaskCompletedCondition(task), reason);
    }

    /// <summary>Forks <paramref name="function"/> lazily; see <see cref="VTask"/> for exactly what that changes.</summary>
    public static VTask<T> Fork<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return new VTask<T>(function);
    }

    /// <summary>
    /// Like <see cref="Fork{T}(Func{T})"/> but returns a struct handle backed by a pooled task: no allocation per fork,
    /// at the price that the handle can be joined only once (see <see cref="VFuture{T}"/>).
    /// </summary>
    public static VFuture<T> ForkOnce<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return new VFuture<T>(VTaskPool<T>.Rent(function));
    }

    /// <summary>Forks <paramref name="action"/> lazily; see <see cref="VTask"/>.</summary>
    public static VTask Fork(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new VActionTask(action);
    }

    public static Task Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Task.Factory.StartNew(s_invokeAction, new VThread(action, true), CancellationToken.None, TaskCreationOptions.DenyChildAttach, VTaskScheduler.Instance);
    }

    public static Task<T> Run<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Task.Factory.StartNew(Invoker<T>.Call, new VThread(function, true), CancellationToken.None, TaskCreationOptions.DenyChildAttach, VTaskScheduler.Instance);
    }

    public static void Wait(Task task)
    {
        Await(task, "VTasks.Wait");
        task.GetAwaiter().GetResult();
    }

    public static T Result<T>(Task<T> task)
    {
        Await(task, "VTasks.Result");
        return task.GetAwaiter().GetResult();
    }

    public static void WaitAll(params Task[] tasks)
    {
        for (int i = 0; i < tasks.Length; i++)
        {
            Task t = tasks[i];
            Await(t, "VTasks.WaitAll");
        }
        for (int i = 0; i < tasks.Length; i++) tasks[i].GetAwaiter().GetResult();
    }
}
