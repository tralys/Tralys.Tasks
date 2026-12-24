namespace Tralys.Tasks;

/// <summary>A single-threaded loop whose <c>Post</c> is total: a continuation runs exactly once — on the loop, the stopping thread, or the pool after.</summary>
public interface ILoop
{
    /// <summary>Metric identity, matching the host's <c>queue.name</c> tag.</summary>
    string Name { get; }

    /// <summary>True only on the thread that currently owns the loop. Another loop may own it too, so whose code runs there shows in which <see cref="Context"/> is current.</summary>
    bool IsOnLoop { get; }

    /// <summary>Reference-identical for the loop's lifetime, and installed on whichever thread runs the loop's continuations.</summary>
    LoopSynchronizationContext Context { get; }

    /// <summary>Runs <paramref name="continuation"/> after everything posted before it, one at a time, whatever thread stops the loop meanwhile.</summary>
    void Post(Action<object?> continuation, object? state, in AwaitLabel label);

    /// <summary>Arms <paramref name="timer"/>. Loop thread only; a stopped loop cancels it inline.</summary>
    void PostAfter(TimeSpan delay, ILoopTimer timer, in AwaitLabel label);
}

/// <summary>One armed delay. The owning loop settles it exactly once, one way or the other.</summary>
public interface ILoopTimer
{
    /// <summary>The delay elapsed on a live loop.</summary>
    void Fire();

    /// <summary>The loop stopped or discarded its timers first; must settle the waiter, as a far-future timer cancels rather than fires early.</summary>
    void Cancel();
}
