namespace VirtualThreads;

/// <summary>Thrown when a thread must wait, nothing else is runnable, and so the wait can never end.</summary>
public sealed class VDeadlockException : Exception
{
    public VDeadlockException(string message) : base(message) { }
}

/// <summary>Thrown when blocking would nest more items than <see cref="VScheduler.MaxNestingDepth"/>.</summary>
public sealed class VNestingLimitException : Exception
{
    public VNestingLimitException(string message) : base(message) { }
}

/// <summary>
/// Thrown by <see cref="VThread.Join()"/> when the thread's body threw. The original exception is the inner exception.
/// Real .NET would terminate the process on an unhandled exception in a thread; the virtual thread stores it instead.
/// </summary>
public sealed class VThreadException : Exception
{
    public VThreadException(string message, Exception inner) : base(message, inner) { }
}
