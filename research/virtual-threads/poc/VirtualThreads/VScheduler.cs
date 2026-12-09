using System.Text;

namespace VirtualThreads;

/// <summary>
/// Nested-execution scheduler. There is exactly one real thread. When a virtual thread blocks, the scheduler runs
/// other runnable work (not-yet-started <see cref="VThread"/>s and tasks queued by <see cref="VTaskScheduler"/>)
/// on top of the blocked thread's stack until the wait condition holds. When nothing is runnable it throws
/// <see cref="VDeadlockException"/>.
///
/// Consequences: a blocked thread cannot resume until everything nested above it has returned, so fork/join and
/// CPU-bound sync-over-async work, but not ping-pong hand-offs. The scheduler is not thread safe and must only be
/// used from one real thread. It uses no blocking API of any kind.
/// </summary>
public static class VScheduler
{
    private const int DefaultMaxNesting = 1000;

    private static VThread s_root = VThread.CreateRoot();
    private static VThread s_current = s_root;
    private static int s_maxNesting = DefaultMaxNesting;
    private static int s_depth;

    // FIFO ring buffer of runnable items. A slot is null once its item has been run directly (a tombstone); the
    // ring keeps s_count slots, s_live of them non-null. Slots are numbered: slot k is at (s_head + k - s_headSeq).
    private static VWork?[] s_queue = new VWork?[16];
    private static int s_head;
    private static int s_count;
    private static int s_live;
    private static int s_headSeq;

    // Threads currently on the stack, bottom first. Index 0 is the root.
    private static VThread[] s_stack = new VThread[16];

    /// <summary>
    /// When true (default), a thread whose captured ExecutionContext is already current runs without an
    /// ExecutionContext.Run: faster, but AsyncLocal writes made by its body are not undone afterwards.
    /// </summary>
    public static bool ElideContextRun { get; set; } = true;

    /// <summary>
    /// When true (default), joining a thread (or waiting on a task) that is still queued runs it directly instead of
    /// running the queue in FIFO order until it comes up. Items ahead of it stay queued.
    /// </summary>
    public static bool TargetedJoin { get; set; } = true;

    /// <summary>The thread whose code is running now. The root thread (id 1) until something nested runs.</summary>
    public static VThread Current => s_current;

    /// <summary>Number of items currently nested on top of the root thread.</summary>
    public static int NestingDepth => s_depth;

    /// <summary>Number of items queued and not yet started.</summary>
    public static int PendingCount => s_live;

    /// <summary>Maximum nesting depth. Exceeding it throws <see cref="VNestingLimitException"/>. Default 1,000.</summary>
    public static int MaxNestingDepth
    {
        get => s_maxNesting;
        set
        {
            if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
            s_maxNesting = value;
        }
    }

    /// <summary>
    /// Blocks the current thread until <paramref name="condition"/> returns true, running other queued work nested
    /// meanwhile. Throws <see cref="VDeadlockException"/> when the condition is false and nothing is runnable.
    /// </summary>
    public static void BlockUntil(Func<bool> condition, string reason)
    {
        if (condition()) return;
        Block(s_callCondition, condition, reason, true);
    }

    /// <summary>Allocation-free form of <see cref="BlockUntil(Func{bool}, string)"/>: pass a static delegate and its state.</summary>
    public static void BlockUntil(Func<object?, bool> condition, object? state, string reason)
    {
        if (condition(state)) return;
        Block(condition, state, reason, true);
    }

    /// <summary>
    /// Like <see cref="BlockUntil(Func{bool}, string)"/> but returns false instead of throwing when the condition is
    /// still false and nothing is runnable. This is the stand-in for timeouts: no real time passes.
    /// </summary>
    public static bool TryBlockUntil(Func<bool> condition, string reason)
    {
        if (condition()) return true;
        return Block(s_callCondition, condition, reason, false);
    }

    /// <summary>Allocation-free form of <see cref="TryBlockUntil(Func{bool}, string)"/>.</summary>
    public static bool TryBlockUntil(Func<object?, bool> condition, object? state, string reason)
    {
        if (condition(state)) return true;
        return Block(condition, state, reason, false);
    }

    /// <summary>Runs queued work nested until the queue is empty. Useful to let fire-and-forget threads finish.</summary>
    public static void RunUntilIdle()
    {
        while (s_live > 0)
        {
            if (s_depth >= s_maxNesting) throw new VNestingLimitException(NestingMessage());
            VWork? t = Dequeue();
            if (t != null) RunNested(t);
        }
    }

    /// <summary>Drops all queued work and resets ids, depth and limit. For tests; must be called with nothing nested.</summary>
    public static void Reset()
    {
        if (s_depth != 0) throw new InvalidOperationException("Reset called while work is nested.");
        ClearQueue();
        VThread.ResetIds();
        s_root = VThread.CreateRoot();
        s_current = s_root;
        s_maxNesting = DefaultMaxNesting;
    }

    /// <summary>Drops queued items without running them. Diagnostics only.</summary>
    internal static void ClearQueue()
    {
        // Dropped items go back to "not started", so a later join on one fails cleanly instead of touching the queue.
        for (int i = 0; i < s_count; i++)
        {
            VWork? w = s_queue[(s_head + i) & (s_queue.Length - 1)];
            if (w != null) w.State = VWork.StateNew;
        }
        Array.Clear(s_queue);
        s_head = 0;
        s_count = 0;
        s_live = 0;
        s_headSeq = 0;
    }

    internal static void Enqueue(VWork t)
    {
        if (s_count == s_queue.Length) Grow();
        t.Seq = s_headSeq + s_count;
        s_queue[(s_head + s_count) & (s_queue.Length - 1)] = t;
        s_count++;
        s_live++;
    }

    private static void Grow()
    {
        var bigger = new VWork?[s_queue.Length * 2];
        for (int i = 0; i < s_count; i++) bigger[i] = s_queue[(s_head + i) & (s_queue.Length - 1)];
        s_queue = bigger;
        s_head = 0;
    }

    internal static VWork? Dequeue()
    {
        while (s_count > 0)
        {
            VWork? t = s_queue[s_head];
            s_queue[s_head] = null;
            s_head = (s_head + 1) & (s_queue.Length - 1);
            s_headSeq++;
            s_count--;
            if (t != null)
            {
                s_live--;
                return t;
            }
        }
        s_live = 0; // nothing left in the ring: whatever the counter said, nothing is runnable
        return null;
    }

    // Takes a queued item out of the queue: freed at either end, tombstoned in the middle.
    private static void Remove(VWork item)
    {
        int mask = s_queue.Length - 1;
        s_queue[(s_head + (item.Seq - s_headSeq)) & mask] = null;
        s_live--;
        while (s_count > 0 && s_queue[s_head] == null)
        {
            s_head = (s_head + 1) & mask;
            s_headSeq++;
            s_count--;
        }
        while (s_count > 0 && s_queue[(s_head + s_count - 1) & mask] == null) s_count--;
    }

    /// <summary>Runs a queued item right now, nested, ahead of the items queued before it.</summary>
    internal static void RunNow(VWork item)
    {
        if (item.State != VWork.StateQueued) return;
        if (s_depth >= s_maxNesting) throw new VNestingLimitException(NestingMessage());
        Remove(item);
        RunNested(item);
    }

    private static readonly Func<object?, bool> s_callCondition = static s => ((Func<bool>)s!)();

    internal static bool Block(Func<object?, bool> condition, object? state, string reason, bool throwOnDeadlock) =>
        Block(new DelegateCondition(condition, state), reason, throwOnDeadlock);

    /// <summary>Blocks until the struct condition holds. The condition is a generic struct so the call is not a delegate call.</summary>
    internal static void BlockUntil<T>(T condition, string reason) where T : struct, IVCondition
    {
        if (condition.IsTrue) return;
        Block(condition, reason, true);
    }

    internal static bool TryBlockUntil<T>(T condition, string reason) where T : struct, IVCondition
    {
        if (condition.IsTrue) return true;
        return Block(condition, reason, false);
    }

    internal static bool Block<T>(T condition, string reason, bool throwOnDeadlock) where T : struct, IVCondition
    {
        VThread cur = s_current;
        string? outerReason = cur.WaitReason; // a task nested under this identity may block while it already waits
        object? outerTarget = cur.WaitTarget;
        cur.WaitReason = reason;
        cur.WaitTarget = condition.Target;
        try
        {
            while (true)
            {
                if (condition.IsTrue) return true;
                if (s_live == 0)
                {
                    if (throwOnDeadlock) throw new VDeadlockException(DeadlockMessage(reason, condition.Target));
                    return false;
                }
                if (s_depth >= s_maxNesting) throw new VNestingLimitException(NestingMessage());
                VWork? next = Dequeue();
                if (next != null) RunNested(next);
            }
        }
        finally
        {
            cur.WaitReason = outerReason;
            cur.WaitTarget = outerTarget;
        }
    }

    private readonly struct DelegateCondition : IVCondition
    {
        private readonly Func<object?, bool> _f;
        private readonly object? _s;

        public DelegateCondition(Func<object?, bool> f, object? s)
        {
            _f = f;
            _s = s;
        }

        public bool IsTrue => _f(_s);
        public object? Target => _s;
    }

    private static void RunNested(VWork item)
    {
        if (!item.TryMarkRunning()) return; // an item never runs twice
        VThread prev = s_current;
        VThread? thread = item.AsThread;
        if (s_depth + 1 >= s_stack.Length) Array.Resize(ref s_stack, s_stack.Length * 2);
        s_depth++;
        s_stack[s_depth] = thread ?? prev;
        if (thread != null) s_current = thread;
        // Execute never throws: VThread bodies, VTask functions and TPL tasks all store their exceptions. So no
        // try/finally is needed to keep the stack bookkeeping straight.
        item.Execute();
        s_stack[s_depth] = null!;
        s_depth--;
        s_current = prev;
        item.MarkCompleted();
    }

    private static string NestingMessage() =>
        "Nesting limit of " + s_maxNesting + " reached while " + s_current.Describe() + " was blocked; "
        + s_live + " item(s) still queued." + Environment.NewLine + Dump();

    private static string DeadlockMessage(string reason, object? target)
    {
        var sb = new StringBuilder();
        sb.Append("Deadlock: ").Append(s_current.Describe()).Append(" is blocked on ").Append(reason);
        if (target != null) sb.Append(" (").Append(target).Append(')');
        sb.Append(" and nothing is runnable. A thread lower on the stack cannot resume until this one returns.");
        sb.AppendLine().Append(Dump());
        return sb.ToString();
    }

    /// <summary>Short description of the threads on the stack, what each waits on, and queued work.</summary>
    public static string Dump()
    {
        var sb = new StringBuilder();
        sb.Append("Stack (bottom first):");
        for (int i = 0; i <= s_depth; i++)
        {
            VThread t = i == 0 ? s_root : s_stack[i];
            sb.AppendLine().Append("  [").Append(i).Append("] ").Append(t.Describe());
            if (t.WaitReason != null)
            {
                sb.Append(" waits on ").Append(t.WaitReason);
                if (t.WaitTarget != null) sb.Append(" (").Append(t.WaitTarget).Append(')');
            }
        }
        sb.AppendLine().Append("Queued: ").Append(s_live);
        return sb.ToString();
    }
}
