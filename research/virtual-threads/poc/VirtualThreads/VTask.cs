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
/// a new one. Lock ownership is therefore not isolated from the joiner.</item>
/// <item>An exception is stored and rethrown by <see cref="Wait"/> / <c>Result</c> as the original exception (no wrapper).</item>
/// <item>The captured <see cref="ExecutionContext"/> is applied as for threads (see <see cref="VScheduler.ElideContextRun"/>).</item>
/// </list>
/// </summary>
public abstract class VTask : VWork
{
    private static readonly Func<object?, bool> s_isCompleted = static s => ((VTask)s!).IsCompleted;
    private static readonly ContextCallback s_runCore = static s => ((VTask)s!).RunCore();

    private ExecutionContext? _context;
    private Exception? _exception;

    internal VTask() { }

    private protected void Queue()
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
    public void Wait()
    {
        if (State != StateCompleted)
        {
            if (State == StateQueued) VScheduler.RunNow(this);
            if (State != StateCompleted) VScheduler.BlockUntil(s_isCompleted, this, "VTask.Wait");
        }
        if (_exception != null) ExceptionDispatchInfo.Throw(_exception);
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
