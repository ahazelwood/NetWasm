namespace VirtualThreads;

/// <summary>
/// A virtual thread. <see cref="Start"/> queues it; the body runs only when some thread blocks (for example in
/// <see cref="Join()"/>) and the scheduler picks it, nested on top of that blocked thread's stack.
/// </summary>
public sealed class VThread : VWork
{
    private static int s_nextId = 2;

    private readonly struct IsCompletedCondition : IVCondition
    {
        private readonly VThread _t;
        public IsCompletedCondition(VThread t) => _t = t;
        public bool IsTrue => _t.State == VWork.StateCompleted;
        public object? Target => _t;
    }


    private static readonly ContextCallback s_runBody = static s => ((VThread)s!).RunBody();

    private Action? _action;
    private Action<object?>? _actionArg;
    private Delegate? _taskFunction;      // the function behind a VTasks.Run task
    private Task? _task;
    private VTaskScheduler? _taskScheduler;
    private object? _arg;
    private ExecutionContext? _context;
    private Exception? _exception;
    private string? _name;
    private readonly int _id;

    internal string? WaitReason;
    internal object? WaitTarget;

    public VThread(Action start)
    {
        ArgumentNullException.ThrowIfNull(start);
        _action = start;
        _id = s_nextId++;
        AsThread = this;
    }

    public VThread(Action<object?> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        _actionArg = start;
        _id = s_nextId++;
        AsThread = this;
    }

    private VThread(int id)
    {
        _id = id;
        State = VWork.StateRunning;
        AsThread = this;
    }

    internal VThread(Task task, VTaskScheduler scheduler)
    {
        _task = task;
        _taskScheduler = scheduler;
        _id = s_nextId++;
        State = VWork.StateQueued;
        AsThread = this;
    }

    // A queue item for VTasks.Run: created before the task, passed to it as its state, and attached to it when the
    // task scheduler queues the task. This lets VTasks.Wait find the item of a still-queued task.
    internal VThread(Delegate taskFunction, bool forTask)
    {
        _taskFunction = taskFunction;
        _id = s_nextId++;
        AsThread = this;
    }

    internal object? TaskFunction => _taskFunction;

    // True for an item made by VTasks.Run that has not been given its task yet.
    internal bool IsUnattachedTaskItem => _taskFunction != null && _task == null && State == VWork.StateNew;

    internal bool IsItemOf(Task task) => ReferenceEquals(_task, task);

    internal void AttachTask(Task task, VTaskScheduler scheduler)
    {
        _task = task;
        _taskScheduler = scheduler;
        State = VWork.StateQueued;
    }

    internal static VThread CreateRoot() => new VThread(1) { _name = "root" };

    internal static void ResetIds() => s_nextId = 2;

    public int ManagedThreadId => _id;

    public string? Name
    {
        get => _name;
        set => _name = value;
    }

    /// <summary>True once started and not yet finished (queued or running).</summary>
    public bool IsAlive => State is VWork.StateQueued or VWork.StateRunning;

    /// <summary>Queues the thread. The body does not run until a thread blocks and the scheduler picks it.</summary>
    public void Start() => StartCore(null);

    /// <summary>Queues the thread, passing <paramref name="parameter"/> to an <see cref="Action{T}"/> body.</summary>
    public void Start(object? parameter) => StartCore(parameter);

    private void StartCore(object? parameter)
    {
        if (State != VWork.StateNew) throw new InvalidOperationException("The virtual thread has already been started.");
        _arg = parameter;
        _context = ExecutionContext.Capture();
        State = VWork.StateQueued;
        VScheduler.Enqueue(this);
    }

    /// <summary>
    /// Blocks until the thread finishes, running other queued work meanwhile. Throws <see cref="VDeadlockException"/>
    /// if it cannot finish. Rethrows an exception that escaped the body, wrapped in <see cref="VThreadException"/>.
    /// </summary>
    public void Join()
    {
        if (State == VWork.StateNew) throw new InvalidOperationException("The virtual thread has not been started.");
        if (State == VWork.StateQueued && VScheduler.TargetedJoin) VScheduler.RunNow(this);
        if (State != VWork.StateCompleted) JoinBlocking();
        if (_exception != null) ThrowFaulted();
    }

    // Kept out of line so the common path (run it directly, then return) stays small.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void JoinBlocking() => VScheduler.BlockUntil(new IsCompletedCondition(this), "VThread.Join");

    /// <summary>
    /// Join with a timeout. No real time passes: it returns false when the thread is unfinished and nothing is
    /// runnable. A faulted thread still rethrows.
    /// </summary>
    public bool Join(int millisecondsTimeout)
    {
        if (millisecondsTimeout < -1) throw new ArgumentOutOfRangeException(nameof(millisecondsTimeout));
        if (millisecondsTimeout == -1) { Join(); return true; }
        if (State == VWork.StateNew) throw new InvalidOperationException("The virtual thread has not been started.");
        if (millisecondsTimeout == 0 && State != VWork.StateCompleted) return false; // a zero timeout only looks
        if (State == VWork.StateQueued && VScheduler.TargetedJoin) VScheduler.RunNow(this);
        if (State != VWork.StateCompleted && !VScheduler.TryBlockUntil(new IsCompletedCondition(this), "VThread.Join")) return false;
        ThrowIfFaulted();
        return true;
    }

    private void ThrowIfFaulted()
    {
        if (_exception != null) ThrowFaulted();
    }

    private void ThrowFaulted()
    {
        throw new VThreadException("Virtual thread " + Describe() + " ended with an unhandled exception: " + _exception.Message, _exception);
    }

    internal override void Execute()
    {
        if (_task != null)
        {
            _taskScheduler!.RunTask(_task); // the task applies its own captured ExecutionContext
            return;
        }
        ExecutionContext? ec = _context;
        _context = null;
        // Skip the context switch when the context captured at Start is the one already current (reference-equal):
        // nothing would change. Cost: AsyncLocal writes made by the body then stay visible to the thread that was
        // blocked, instead of being undone when the body returns. Set ElideContextRun = false for the strict path.
        if (ec == null || (VScheduler.ElideContextRun && ReferenceEquals(ec, ExecutionContext.Capture()))) RunBody();
        else ExecutionContext.Run(ec, s_runBody, this);
    }

    private void RunBody()
    {
        try
        {
            // Drop the body and its argument before running it, so a finished thread that is still referenced (by a
            // joiner, a lock owner field or user code) does not keep its closure and captured state alive.
            Action? a = _action;
            Action<object?>? b = _actionArg;
            object? arg = _arg;
            _action = null;
            _actionArg = null;
            _arg = null;
            if (a != null) a();
            else b!(arg);
        }
        catch (Exception e)
        {
            _exception = e;
        }
    }

    internal string Describe() => "#" + _id + (_name != null ? " '" + _name + "'" : "");

    public override string ToString() => "VThread " + Describe();
}
