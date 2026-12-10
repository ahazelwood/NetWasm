using System.Runtime.CompilerServices;

namespace VirtualThreads;

/// <summary>
/// A re-entrant lock with a real owner <see cref="VThread"/> and a recursion count.
///
/// With nested execution the owner of a lock is always lower on the stack than any thread that blocks on it, and
/// the owner cannot resume until the blocked thread returns. So entering a lock held by another thread always ends
/// in <see cref="VDeadlockException"/> (or, if other work is runnable, runs it first and then deadlocks). That is
/// expected and by design; a lock is only useful here to detect misuse and to keep re-entrancy semantics.
/// </summary>
public sealed class VLock
{
    private readonly struct IsFreeCondition : IVCondition
    {
        private readonly VLock _l;
        public IsFreeCondition(VLock l) => _l = l;
        public bool IsTrue => _l._owner == null || _l._owner.IsCompleted;
        public object? Target => _l;
    }


    private VThread? _owner;
    private int _count;

    public VThread? Owner => _owner;

    public int RecursionCount => _count;

    public bool IsHeldByCurrentThread => _owner == VScheduler.Current;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Enter()
    {
        VThread cur = VScheduler.Current;
        VThread? owner = _owner;
        if (owner == null)
        {
            _owner = cur;
            _count = 1;
        }
        else if (owner == cur)
        {
            _count++;
        }
        else
        {
            EnterContended(cur);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EnterContended(VThread cur)
    {
        // A lock whose owner has finished was abandoned (the thread ended without releasing it, for example on an
        // exception inside Monitor.Wait). Real .NET would have crashed; here it is reclaimed.
        if (_owner!.IsCompleted)
        {
            _owner = cur;
            _count = 1;
            return;
        }
        VScheduler.BlockUntil(new IsFreeCondition(this), "VLock.Enter");
        _owner = cur;
        _count = 1;
    }

    /// <summary>Takes the lock if it is free or already owned by the current thread. Never blocks.</summary>
    public bool TryEnter()
    {
        VThread cur = VScheduler.Current;
        if (_owner == null)
        {
            _owner = cur;
            _count = 1;
            return true;
        }
        if (_owner == cur)
        {
            _count++;
            return true;
        }
        if (_owner!.IsCompleted)
        {
            _owner = cur;
            _count = 1;
            return true;
        }
        return false;
    }

    /// <summary>Like <see cref="TryEnter()"/> but, for a non-zero timeout, runs other work first. No real time passes.</summary>
    public bool TryEnter(int millisecondsTimeout)
    {
        if (TryEnter()) return true;
        if (millisecondsTimeout == 0) return false;
        if (millisecondsTimeout == -1) { Enter(); return true; }
        if (!VScheduler.TryBlockUntil(new IsFreeCondition(this), "VLock.Enter")) return false;
        _owner = VScheduler.Current;
        _count = 1;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Exit()
    {
        if (_owner != VScheduler.Current) ThrowNotHeld();
        if (--_count == 0) _owner = null;
    }

    private static void ThrowNotHeld() => throw new SynchronizationLockException("The lock is not held by the current virtual thread.");

    /// <summary>Releases the lock fully and returns the recursion count to restore with <see cref="EnterWithCount"/>.</summary>
    internal int ReleaseFully()
    {
        if (_owner != VScheduler.Current) throw new SynchronizationLockException("The lock is not held by the current virtual thread.");
        int count = _count;
        _count = 0;
        _owner = null;
        return count;
    }

    internal void EnterWithCount(int count)
    {
        Enter();
        _count = count;
    }

    /// <summary>Enters the lock and returns a scope that exits it on dispose: <c>using (l.EnterScope()) { ... }</c>.</summary>
    public Scope EnterScope()
    {
        Enter();
        return new Scope(this);
    }

    public ref struct Scope
    {
        private VLock? _lock;

        internal Scope(VLock l) => _lock = l;

        public void Dispose()
        {
            VLock? l = _lock;
            if (l == null) return;
            _lock = null;
            l.Exit();
        }
    }

    public override string ToString() =>
        _owner == null ? "VLock free" : "VLock owner=" + _owner.Describe() + " count=" + _count;
}
