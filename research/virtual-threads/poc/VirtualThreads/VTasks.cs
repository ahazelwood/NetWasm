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
    private static readonly Func<object?, bool> s_isCompleted = static s => ((Task)s!).IsCompleted;

    public static Task Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.DenyChildAttach, VTaskScheduler.Instance);
    }

    public static Task<T> Run<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Task.Factory.StartNew(function, CancellationToken.None, TaskCreationOptions.DenyChildAttach, VTaskScheduler.Instance);
    }

    public static void Wait(Task task)
    {
        if (!task.IsCompleted) VScheduler.BlockUntil(s_isCompleted, task, "VTasks.Wait");
        task.GetAwaiter().GetResult();
    }

    public static T Result<T>(Task<T> task)
    {
        if (!task.IsCompleted) VScheduler.BlockUntil(s_isCompleted, task, "VTasks.Result");
        return task.GetAwaiter().GetResult();
    }

    public static void WaitAll(params Task[] tasks)
    {
        for (int i = 0; i < tasks.Length; i++)
        {
            Task t = tasks[i];
            if (!t.IsCompleted) VScheduler.BlockUntil(s_isCompleted, t, "VTasks.WaitAll");
        }
        for (int i = 0; i < tasks.Length; i++) tasks[i].GetAwaiter().GetResult();
    }
}
