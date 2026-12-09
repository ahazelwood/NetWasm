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
    private sealed class Waiter
    {
        public bool Pulsed;
        public bool Cancelled;
    }

    private sealed class State
    {
        public readonly VLock Lock = new VLock();
        public Queue<Waiter>? Waiters;
        public override string ToString() => Lock.ToString();
    }

    private static readonly ConditionalWeakTable<object, State> s_states = new();
    private static readonly ConditionalWeakTable<object, State>.CreateValueCallback s_create = static _ => new State();
    private static readonly Func<object?, bool> s_isPulsed = static s => ((Waiter)s!).Pulsed;

    private static State GetState(object obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return s_states.GetValue(obj, s_create);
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
        State st = GetState(obj);
        VLock l = st.Lock;
        if (!l.IsHeldByCurrentThread) throw new SynchronizationLockException("Wait requires the monitor to be held.");

        var waiter = new Waiter();
        (st.Waiters ??= new Queue<Waiter>()).Enqueue(waiter);
        int count = l.ReleaseFully();
        bool pulsed;
        try
        {
            if (millisecondsTimeout == -1)
            {
                VScheduler.BlockUntil(s_isPulsed, waiter, "VMonitor.Wait");
                pulsed = true;
            }
            else
            {
                pulsed = VScheduler.TryBlockUntil(s_isPulsed, waiter, "VMonitor.Wait");
            }
        }
        catch
        {
            waiter.Cancelled = true;
            throw;
        }
        finally
        {
            if (!waiter.Pulsed) waiter.Cancelled = true;
        }
        l.EnterWithCount(count);
        return pulsed;
    }

    public static void Pulse(object obj)
    {
        State st = GetState(obj);
        if (!st.Lock.IsHeldByCurrentThread) throw new SynchronizationLockException("Pulse requires the monitor to be held.");
        Queue<Waiter>? q = st.Waiters;
        while (q != null && q.Count > 0)
        {
            Waiter w = q.Dequeue();
            if (w.Cancelled) continue;
            w.Pulsed = true;
            return;
        }
    }

    public static void PulseAll(object obj)
    {
        State st = GetState(obj);
        if (!st.Lock.IsHeldByCurrentThread) throw new SynchronizationLockException("PulseAll requires the monitor to be held.");
        Queue<Waiter>? q = st.Waiters;
        while (q != null && q.Count > 0)
        {
            Waiter w = q.Dequeue();
            if (!w.Cancelled) w.Pulsed = true;
        }
    }
}
