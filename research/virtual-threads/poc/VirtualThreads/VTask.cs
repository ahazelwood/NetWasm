using System.Runtime.ExceptionServices;

namespace VirtualThreads;

/// <summary>
/// A lazily forked piece of work: one object holding the function, its context, status, result and exception. It is
/// queued like a thread, but joining it before it has run (<see cref="Wait"/>, <see cref="VTask{T}.Result"/>)
/// just runs the function inline, as a call, so on one core nothing is paid for forking work that is joined at once.
///
/// What differs from a <see cref="VThread"/> or a TPL task queued to <see cref="VTaskScheduler"/>:
/// <list type="bullet">
/// <item>The function runs when it is first joined, or when some thread blocks and the scheduler reaches it, whichever
/// comes first. A thread that never joins it and never blocks never runs it.</item>
/// <item>It runs under the identity of whichever thread runs it (<see cref="VScheduler.Current"/> does not change), not
/// a new one. That is the joiner when it is joined, but when it is reached from the queue it is whichever thread
/// happened to block, so it can re-enter that thread's locks and see invariants that thread has temporarily broken.
/// Use a <see cref="VThread"/> where lock ownership must be isolated.</item>
/// <item>An exception is stored and rethrown by <see cref="Wait"/> / <c>Result</c> as the original exception (no wrapper).</item>
/// <item>The captured <see cref="ExecutionContext"/> is applied as for threads (see <see cref="VScheduler.ElideContextRun"/>).</item>
/// </list>
/// </summary>
public abstract class VTask : VWork
{
    private readonly struct IsCompletedCondition : IVCondition
    {
        private readonly VTask _t;
        public IsCompletedCondition(VTask t) => _t = t;
        public bool IsTrue => _t.State == StateCompleted;
        public object? Target => _t;
    }

    private static readonly ContextCallback s_runCore = static s => ((VTask)s!).RunCore();

    private ExecutionContext? _context;
    private Exception? _exception;

    // Bumped each time a pooled task is recycled, so a stale VFuture<T> handle can be told apart.
    internal int Generation;

    internal VTask() { }

    internal Exception? TakeException()
    {
        Exception? e = _exception;
        _exception = null;
        return e;
    }

    internal void ResetForReuse()
    {
        _context = null;
        _exception = null;
        State = StateNew;
        Generation++;
    }

    internal void Queue()
    {
        _context = ExecutionContext.Capture();
        State = StateQueued;
        VScheduler.Enqueue(this);
    }

    private protected abstract void RunCore();

    internal override void Execute()
    {
        ExecutionContext? ec = _context;
        _context = null;
        try
        {
            if (ec == null || (VScheduler.ElideContextRun && ReferenceEquals(ec, ExecutionContext.Capture()))) RunCore();
            else ExecutionContext.Run(ec, s_runCore, this);
        }
        catch (Exception e)
        {
            _exception = e;
        }
    }

    /// <summary>
    /// Waits for the work: runs it inline if it has not started, otherwise blocks like any wait. Rethrows the original
    /// exception if the function threw. A task that is running further down the stack cannot finish: deadlock.
    /// </summary>
    public void Wait() => WaitCore(true);

    internal void WaitCore(bool throwStoredException)
    {
        if (State != StateCompleted)
        {
            if (State == StateQueued) VScheduler.RunNow(this);
            if (State != StateCompleted) VScheduler.BlockUntil(new IsCompletedCondition(this), "VTask.Wait");
        }
        if (throwStoredException && _exception != null) ExceptionDispatchInfo.Throw(_exception);
    }
}

public sealed class VTask<T> : VTask
{
    private Func<T>? _function;
    private T? _result;

    internal VTask(Func<T> function)
    {
        _function = function;
        Queue();
    }

    internal VTask() { }

    internal void Init(Func<T> function) => _function = function;

    internal T TakeResult()
    {
        T r = _result!;
        _result = default;
        return r;
    }

    private protected override void RunCore()
    {
        Func<T> f = _function!;
        _function = null;
        _result = f();
    }

    public T Result
    {
        get
        {
            Wait();
            return _result!;
        }
    }
}

internal sealed class VActionTask : VTask
{
    private Action? _action;

    internal VActionTask(Action action)
    {
        _action = action;
        Queue();
    }

    private protected override void RunCore()
    {
        Action a = _action!;
        _action = null;
        a();
    }
}

/// <summary>
/// Handle to a pooled lazy fork (<see cref="VTasks.ForkOnce{T}"/>): a struct, so forking allocates nothing once the
/// pool is warm. It can be joined exactly once: <see cref="Result"/> takes the result, rethrows a stored exception,
/// and returns the task object to the pool; any later use of the same handle throws
/// <see cref="InvalidOperationException"/>. A handle that is never joined costs nothing and is simply not recycled.
/// </summary>
public readonly struct VFuture<T>
{
    private readonly VTask<T>? _task;
    private readonly int _generation;

    internal VFuture(VTask<T> task)
    {
        _task = task;
        _generation = task.Generation;
    }

    public bool IsValid => _task != null && _task.Generation == _generation;

    public T Result
    {
        get
        {
            VTask<T>? t = _task;
            if (t == null || t.Generation != _generation) throw new InvalidOperationException("The future was already joined (or is default).");
            t.WaitCore(false);
            Exception? e = t.TakeException();
            T r = t.TakeResult();
            VTaskPool<T>.Return(t);
            if (e != null) ExceptionDispatchInfo.Throw(e);
            return r;
        }
    }
}

internal static class VTaskPool<T>
{
    private static VTask<T>[] s_items = new VTask<T>[16];
    private static int s_count;

    public static VTask<T> Rent(Func<T> function)
    {
        VTask<T> t;
        if (s_count > 0)
        {
            t = s_items[--s_count];
            s_items[s_count] = null!;
        }
        else
        {
            t = new VTask<T>();
        }
        t.Init(function);
        t.Queue();
        return t;
    }

    public static void Return(VTask<T> t)
    {
        t.ResetForReuse();
        if (s_count == s_items.Length) Array.Resize(ref s_items, s_count * 2);
        s_items[s_count++] = t;
    }
}
