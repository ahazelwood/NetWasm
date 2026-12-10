using System.Runtime.CompilerServices;

namespace VirtualThreads;

/// <summary>
/// Object-keyed monitor, the virtual counterpart of <see cref="System.Threading.Monitor"/> (never called here).
/// State lives in a <see cref="ConditionalWeakTable{TKey, TValue}"/> so it dies with the key.
///
/// <see cref="Wait(object)"/> releases the lock fully, blocks until pulsed (running other work nested), then
/// reacquires at the same recursion count. It completes only if a thread nested above the waiter pulses it; a pulse
/// from a thread lower on the stack can never arrive and ends in <see cref="VDeadlockException"/>.
/// </summary>
public static class VMonitor
{
    private static readonly object s_emptyKey = new object(); // the cache's "no key" value; never a user's key
    private static readonly ConditionalWeakTable<object, VMonitorState> s_states = new();
    private static readonly ConditionalWeakTable<object, VMonitorState>.CreateValueCallback s_create = static _ => new VMonitorState();

    // One-entry cache in front of the table lookup. It holds the last key strongly, so that one object stays alive
    // until another is used or <see cref="ClearCache"/> is called.
    private static object? s_lastKey = s_emptyKey;
    private static VMonitorState? s_lastState;

    /// <summary>Forgets the cached last key, so it can be collected.</summary>
    public static void ClearCache()
    {
        s_lastKey = s_emptyKey;
        s_lastState = null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static VMonitorState GetState(object obj) =>
        ReferenceEquals(obj, s_lastKey) ? s_lastState! : GetStateSlow(obj);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static VMonitorState GetStateSlow(object obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        VMonitorState st;
        if (obj is IVLockable lockable) st = lockable.MonitorState ??= new VMonitorState();
        else st = s_states.GetValue(obj, s_create);
        s_lastKey = obj;
        s_lastState = st;
        return st;
    }

    public static void Enter(object obj) => GetState(obj).Lock.Enter();

    public static bool TryEnter(object obj) => GetState(obj).Lock.TryEnter();

    public static bool TryEnter(object obj, int millisecondsTimeout) => GetState(obj).Lock.TryEnter(millisecondsTimeout);

    public static void Exit(object obj) => GetState(obj).Lock.Exit();

    public static bool IsEntered(object obj) => GetState(obj).Lock.IsHeldByCurrentThread;

    public static void Wait(object obj) => Wait(obj, -1);

    /// <summary>
    /// Waits for a pulse. A timeout is not real time: with a finite timeout it returns false when the pulse has not
    /// arrived and nothing is runnable. The lock is reacquired in either case.
    /// </summary>
    public static bool Wait(object obj, int millisecondsTimeout)
    {
        if (millisecondsTimeout < -1) throw new ArgumentOutOfRangeException(nameof(millisecondsTimeout));
        VMonitorState st = GetState(obj);
        VLock l = st.Lock;
        if (!l.IsHeldByCurrentThread) throw new SynchronizationLockException("Wait requires the monitor to be held.");
        if (millisecondsTimeout == 0) return false; // a zero timeout only looks: nothing can pulse meanwhile

        // A waiter is just a ticket number: no object per wait. A pulse hands out the lowest unclaimed ticket.
        var cond = new PulseCondition(st, st.WaitTail++);
        int count = l.ReleaseFully();
        bool pulsed;
        try
        {
            if (millisecondsTimeout == -1)
            {
                VScheduler.BlockUntil(cond, "VMonitor.Wait");
                pulsed = true;
            }
            else
            {
                pulsed = VScheduler.TryBlockUntil(cond, "VMonitor.Wait");
            }
        }
        catch
        {
            st.Cancel(cond.Ticket);
            l.EnterWithCount(count); // like Monitor.Wait, the caller still owns the lock when an exception arrives
            throw;
        }
        if (!pulsed) st.Cancel(cond.Ticket);
        l.EnterWithCount(count);
        return pulsed;
    }

    private readonly struct PulseCondition : IVCondition
    {
        private readonly VMonitorState _state;
        public readonly int Ticket;

        public PulseCondition(VMonitorState state, int ticket)
        {
            _state = state;
            Ticket = ticket;
        }

        public bool IsTrue => _state.PulseHead - Ticket > 0;
        public object? Target => _state;
    }

    public static void Pulse(object obj)
    {
        VMonitorState st = GetState(obj);
        if (!st.Lock.IsHeldByCurrentThread) throw new SynchronizationLockException("Pulse requires the monitor to be held.");
        st.PulseOne();
    }

    public static void PulseAll(object obj)
    {
        VMonitorState st = GetState(obj);
        if (!st.Lock.IsHeldByCurrentThread) throw new SynchronizationLockException("PulseAll requires the monitor to be held.");
        st.PulseAll();
    }
}

/// <summary>The lock and wait queue behind a <see cref="VMonitor"/> key.</summary>
public sealed class VMonitorState
{
    internal readonly VLock Lock = new VLock();

    // Tickets: a waiter takes WaitTail++; it is pulsed once PulseHead has passed its ticket. Tickets of waiters that
    // gave up (timeout, deadlock) are remembered so a pulse skips them.
    internal int WaitTail;
    internal int PulseHead;
    private HashSet<int>? _cancelled;

    internal void PulseOne()
    {
        while (PulseHead != WaitTail)
        {
            int t = PulseHead++;
            if (_cancelled == null || !_cancelled.Remove(t)) return;
        }
    }

    internal void PulseAll()
    {
        PulseHead = WaitTail;
        _cancelled?.Clear();
    }

    internal void Cancel(int ticket)
    {
        if (ticket - PulseHead >= 0) (_cancelled ??= new HashSet<int>()).Add(ticket); // not pulsed yet
    }

    public override string ToString() => Lock.ToString();
}

/// <summary>
/// Implemented by a type that keeps its <see cref="VMonitor"/> state in a field, so <see cref="VMonitor"/> needs no
/// table lookup for it: <c>public VMonitorState? MonitorState { get; set; }</c> (an auto property is enough).
/// </summary>
public interface IVLockable
{
    VMonitorState? MonitorState { get; set; }
}
