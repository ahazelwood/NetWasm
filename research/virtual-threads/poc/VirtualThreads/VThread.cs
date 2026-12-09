namespace VirtualThreads;

/// <summary>
/// A virtual thread. <see cref="Start"/> queues it; the body runs only when some thread blocks (for example in
/// <see cref="Join()"/>) and the scheduler picks it, nested on top of that blocked thread's stack.
/// </summary>
public sealed class VThread
{
    private const int StateNew = 0, StateQueued = 1, StateRunning = 2, StateCompleted = 3;

    private static int s_nextId = 2;

    private static readonly Func<object?, bool> s_isCompleted = static s => ((VThread)s!).IsCompleted;

    private static readonly ContextCallback s_runBody = static s => ((VThread)s!).RunBody();

    private readonly Delegate? _body;     // Action or Action<object?>; null for task items
    private readonly Task? _task;
    private readonly VTaskScheduler? _taskScheduler;
    private object? _arg;
    private ExecutionContext? _context;
    private int _state;
    private Exception? _exception;
    private string? _name;
    private readonly int _id;

    internal string? WaitReason;
    internal object? WaitTarget;

    public VThread(Action start)
    {
        ArgumentNullException.ThrowIfNull(start);
        _body = start;
        _id = s_nextId++;
    }

    public VThread(Action<object?> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        _body = start;
        _id = s_nextId++;
    }

    private VThread(int id)
    {
        _id = id;
        _state = StateRunning;
    }

    internal VThread(Task task, VTaskScheduler scheduler)
    {
        _task = task;
        _taskScheduler = scheduler;
        _id = s_nextId++;
        _state = StateQueued;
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
    public bool IsAlive => _state is StateQueued or StateRunning;

    public bool IsCompleted => _state == StateCompleted;

    /// <summary>Queues the thread. The body does not run until a thread blocks and the scheduler picks it.</summary>
    public void Start() => StartCore(null);

    /// <summary>Queues the thread, passing <paramref name="parameter"/> to an <see cref="Action{T}"/> body.</summary>
    public void Start(object? parameter) => StartCore(parameter);

    private void StartCore(object? parameter)
    {
        if (_state != StateNew) throw new InvalidOperationException("The virtual thread has already been started.");
        _arg = parameter;
        _context = ExecutionContext.Capture();
        _state = StateQueued;
        VScheduler.Enqueue(this);
    }

    /// <summary>
    /// Blocks until the thread finishes, running other queued work meanwhile. Throws <see cref="VDeadlockException"/>
    /// if it cannot finish. Rethrows an exception that escaped the body, wrapped in <see cref="VThreadException"/>.
    /// </summary>
    public void Join()
    {
        if (_state == StateNew) throw new InvalidOperationException("The virtual thread has not been started.");
        if (_state != StateCompleted) VScheduler.BlockUntil(s_isCompleted, this, "VThread.Join");
        ThrowIfFaulted();
    }

    /// <summary>
    /// Join with a timeout. No real time passes: it returns false when the thread is unfinished and nothing is
    /// runnable. A faulted thread still rethrows.
    /// </summary>
    public bool Join(int millisecondsTimeout)
    {
        if (millisecondsTimeout < -1) throw new ArgumentOutOfRangeException(nameof(millisecondsTimeout));
        if (millisecondsTimeout == -1) { Join(); return true; }
        if (_state == StateNew) throw new InvalidOperationException("The virtual thread has not been started.");
        if (_state != StateCompleted && !VScheduler.TryBlockUntil(s_isCompleted, this, "VThread.Join")) return false;
        ThrowIfFaulted();
        return true;
    }

    private void ThrowIfFaulted()
    {
        if (_exception != null)
            throw new VThreadException("Virtual thread " + Describe() + " ended with an unhandled exception: " + _exception.Message, _exception);
    }

    internal bool TryMarkRunning()
    {
        if (_state != StateQueued) return false;
        _state = StateRunning;
        return true;
    }

    internal void MarkCompleted() => _state = StateCompleted;

    internal void Execute()
    {
        if (_task != null)
        {
            _taskScheduler!.RunTask(_task); // the task applies its own captured ExecutionContext
            return;
        }
        ExecutionContext? ec = _context;
        _context = null;
        if (ec == null) RunBody();
        else ExecutionContext.Run(ec, s_runBody, this);
    }

    private void RunBody()
    {
        try
        {
            if (_body is Action a) a();
            else ((Action<object?>)_body!)(_arg);
        }
        catch (Exception e)
        {
            _exception = e;
        }
    }

    internal string Describe() => "#" + _id + (_name != null ? " '" + _name + "'" : "");

    public override string ToString() => "VThread " + Describe();
}
