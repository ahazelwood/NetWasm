namespace VirtualThreads;

/// <summary>Virtual manual-reset event. <see cref="Wait()"/> runs other work nested until the event is set.</summary>
public sealed class VManualResetEvent
{
    private readonly struct IsSetCondition : IVCondition
    {
        private readonly VManualResetEvent _e;
        public IsSetCondition(VManualResetEvent e) => _e = e;
        public bool IsTrue => _e._set;
        public object? Target => _e;
    }

    private bool _set;

    public VManualResetEvent(bool initialState = false) => _set = initialState;

    public bool IsSet => _set;

    public void Set() => _set = true;

    public void Reset() => _set = false;

    public void Wait()
    {
        if (!_set) VScheduler.BlockUntil(new IsSetCondition(this), "VManualResetEvent.Wait");
    }

    /// <summary>Returns false when still unset and nothing is runnable. No real time passes.</summary>
    public bool Wait(int millisecondsTimeout)
    {
        if (_set) return true;
        if (millisecondsTimeout == 0) return false;
        if (millisecondsTimeout == -1) { Wait(); return true; }
        return VScheduler.TryBlockUntil(new IsSetCondition(this), "VManualResetEvent.Wait");
    }

    public override string ToString() => "VManualResetEvent " + (_set ? "set" : "unset");
}

/// <summary>Virtual auto-reset event: a successful wait consumes the signal.</summary>
public sealed class VAutoResetEvent
{
    private readonly struct IsSetCondition : IVCondition
    {
        private readonly VAutoResetEvent _e;
        public IsSetCondition(VAutoResetEvent e) => _e = e;
        public bool IsTrue => _e._set;
        public object? Target => _e;
    }

    private bool _set;

    public VAutoResetEvent(bool initialState = false) => _set = initialState;

    public bool IsSet => _set;

    public void Set() => _set = true;

    public void Reset() => _set = false;

    public void Wait()
    {
        if (!_set) VScheduler.BlockUntil(new IsSetCondition(this), "VAutoResetEvent.Wait");
        _set = false;
    }

    public bool Wait(int millisecondsTimeout)
    {
        if (!_set)
        {
            if (millisecondsTimeout == 0) return false;
            if (millisecondsTimeout == -1) VScheduler.BlockUntil(new IsSetCondition(this), "VAutoResetEvent.Wait");
            else if (!VScheduler.TryBlockUntil(new IsSetCondition(this), "VAutoResetEvent.Wait")) return false;
        }
        _set = false;
        return true;
    }

    public override string ToString() => "VAutoResetEvent " + (_set ? "set" : "unset");
}

/// <summary>Virtual counting semaphore. The uncontended path allocates nothing.</summary>
public sealed class VSemaphore
{
    private readonly struct HasCountCondition : IVCondition
    {
        private readonly VSemaphore _s;
        public HasCountCondition(VSemaphore s) => _s = s;
        public bool IsTrue => _s._count > 0;
        public object? Target => _s;
    }

    private int _count;
    private readonly int _max;

    public VSemaphore(int initialCount, int maxCount = int.MaxValue)
    {
        if (initialCount < 0 || initialCount > maxCount) throw new ArgumentOutOfRangeException(nameof(initialCount));
        if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount));
        _count = initialCount;
        _max = maxCount;
    }

    public int CurrentCount => _count;

    public void Wait()
    {
        if (_count == 0) VScheduler.BlockUntil(new HasCountCondition(this), "VSemaphore.Wait");
        _count--;
    }

    /// <summary>Returns false when no count is available and nothing is runnable. No real time passes.</summary>
    public bool Wait(int millisecondsTimeout)
    {
        if (_count == 0)
        {
            if (millisecondsTimeout == 0) return false;
            if (millisecondsTimeout == -1) VScheduler.BlockUntil(new HasCountCondition(this), "VSemaphore.Wait");
            else if (!VScheduler.TryBlockUntil(new HasCountCondition(this), "VSemaphore.Wait")) return false;
        }
        _count--;
        return true;
    }

    /// <summary>Returns the count before the release. Throws <see cref="SemaphoreFullException"/> past the maximum.</summary>
    public int Release(int releaseCount = 1)
    {
        if (releaseCount < 1) throw new ArgumentOutOfRangeException(nameof(releaseCount));
        int prev = _count;
        if (releaseCount > _max - prev) throw new SemaphoreFullException();
        _count = prev + releaseCount;
        return prev;
    }

    public override string ToString() => "VSemaphore count=" + _count + "/" + _max;
}

/// <summary>Virtual countdown event.</summary>
public sealed class VCountdownEvent
{
    private readonly struct IsZeroCondition : IVCondition
    {
        private readonly VCountdownEvent _e;
        public IsZeroCondition(VCountdownEvent e) => _e = e;
        public bool IsTrue => _e._count == 0;
        public object? Target => _e;
    }

    private int _count;

    public VCountdownEvent(int initialCount)
    {
        if (initialCount < 0) throw new ArgumentOutOfRangeException(nameof(initialCount));
        _count = initialCount;
    }

    public int CurrentCount => _count;

    public bool IsSet => _count == 0;

    /// <summary>Returns true when this signal brought the count to zero.</summary>
    public bool Signal(int signalCount = 1)
    {
        if (signalCount < 1) throw new ArgumentOutOfRangeException(nameof(signalCount));
        if (signalCount > _count) throw new InvalidOperationException("Signalled more than the current count.");
        _count -= signalCount;
        return _count == 0;
    }

    public void AddCount(int signalCount = 1)
    {
        if (signalCount < 1) throw new ArgumentOutOfRangeException(nameof(signalCount));
        if (_count == 0) throw new InvalidOperationException("The event is already set.");
        _count += signalCount;
    }

    public void Reset(int count) => _count = count;

    public void Wait()
    {
        if (_count != 0) VScheduler.BlockUntil(new IsZeroCondition(this), "VCountdownEvent.Wait");
    }

    public bool Wait(int millisecondsTimeout)
    {
        if (_count == 0) return true;
        if (millisecondsTimeout == 0) return false;
        if (millisecondsTimeout == -1) { Wait(); return true; }
        return VScheduler.TryBlockUntil(new IsZeroCondition(this), "VCountdownEvent.Wait");
    }

    public override string ToString() => "VCountdownEvent count=" + _count;
}
