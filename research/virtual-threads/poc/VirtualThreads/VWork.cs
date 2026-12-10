namespace VirtualThreads;

/// <summary>A unit of work the scheduler can run nested: a <see cref="VThread"/> or a forked task.</summary>
public abstract class VWork
{
    internal const int StateNew = 0, StateQueued = 1, StateRunning = 2, StateCompleted = 3;

    internal int State;

    // Links in the scheduler's run queue while queued; null otherwise.
    internal VWork? Next;
    internal VWork? Prev;

    // The thread identity the work runs under, or null to run under whichever thread is current.
    internal VThread? AsThread;

    internal VWork() { }

    internal abstract void Execute();

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal bool TryMarkRunning()
    {
        if (State != StateQueued) return false;
        State = StateRunning;
        return true;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal void MarkCompleted() => State = StateCompleted;

    public bool IsCompleted => State == StateCompleted;
}
