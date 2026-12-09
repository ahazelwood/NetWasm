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

    // FIFO ring buffer of runnable items.
    private static VThread?[] s_queue = new VThread?[16];
    private static int s_head;
    private static int s_count;

    // Threads currently on the stack, bottom first. Index 0 is the root.
    private static VThread[] s_stack = new VThread[16];

    /// <summary>The thread whose code is running now. The root thread (id 1) until something nested runs.</summary>
    public static VThread Current => s_current;

    /// <summary>Number of items currently nested on top of the root thread.</summary>
    public static int NestingDepth => s_depth;

    /// <summary>Number of items queued and not yet started.</summary>
    public static int PendingCount => s_count;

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
        while (s_count > 0)
        {
            if (s_depth >= s_maxNesting) throw new VNestingLimitException(NestingMessage());
            VThread? t = Dequeue();
            if (t != null) RunNested(t);
        }
    }

    /// <summary>Drops all queued work and resets ids, depth and limit. For tests; must be called with nothing nested.</summary>
    public static void Reset()
    {
        if (s_depth != 0) throw new InvalidOperationException("Reset called while work is nested.");
        Array.Clear(s_queue);
        s_head = 0;
        s_count = 0;
        VThread.ResetIds();
        s_root = VThread.CreateRoot();
        s_current = s_root;
        s_maxNesting = DefaultMaxNesting;
    }

    internal static void Enqueue(VThread t)
    {
        if (s_count == s_queue.Length) Grow();
        s_queue[(s_head + s_count) & (s_queue.Length - 1)] = t;
        s_count++;
    }

    private static void Grow()
    {
        var bigger = new VThread?[s_queue.Length * 2];
        for (int i = 0; i < s_count; i++) bigger[i] = s_queue[(s_head + i) & (s_queue.Length - 1)];
        s_queue = bigger;
        s_head = 0;
    }

    private static VThread? Dequeue()
    {
        VThread? t = s_queue[s_head];
        s_queue[s_head] = null;
        s_head = (s_head + 1) & (s_queue.Length - 1);
        s_count--;
        return t;
    }

    private static readonly Func<object?, bool> s_callCondition = static s => ((Func<bool>)s!)();

    private static bool Block(Func<object?, bool> condition, object? state, string reason, bool throwOnDeadlock)
    {
        VThread cur = s_current;
        cur.WaitReason = reason;
        cur.WaitTarget = state;
        try
        {
            while (true)
            {
                if (condition(state)) return true;
                if (s_count == 0)
                {
                    if (throwOnDeadlock) throw new VDeadlockException(DeadlockMessage(reason, state));
                    return false;
                }
                if (s_depth >= s_maxNesting) throw new VNestingLimitException(NestingMessage());
                VThread? next = Dequeue();
                if (next != null) RunNested(next);
            }
        }
        finally
        {
            cur.WaitReason = null;
            cur.WaitTarget = null;
        }
    }

    private static void RunNested(VThread item)
    {
        if (!item.TryMarkRunning()) return; // an item never runs twice
        VThread prev = s_current;
        if (s_depth + 1 >= s_stack.Length) Array.Resize(ref s_stack, s_stack.Length * 2);
        s_depth++;
        s_stack[s_depth] = item;
        s_current = item;
        try
        {
            item.Execute();
        }
        finally
        {
            s_stack[s_depth] = null!;
            s_depth--;
            s_current = prev;
            item.MarkCompleted();
        }
    }

    private static string NestingMessage() =>
        "Nesting limit of " + s_maxNesting + " reached while " + s_current.Describe() + " was blocked; "
        + s_count + " item(s) still queued." + Environment.NewLine + Dump();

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
        sb.AppendLine().Append("Queued: ").Append(s_count);
        return sb.ToString();
    }
}
