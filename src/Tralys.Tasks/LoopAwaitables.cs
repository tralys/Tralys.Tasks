using System.Runtime.CompilerServices;

namespace Tralys.Tasks;

/// <summary>What a loop offers an <c>await</c>, and work that only its own thread may run.</summary>
public static class LoopAwaitables
{
    internal static readonly Action<object?> RunAction = static s => CallbackState.As<Action>(s)();

    /// <summary>Completes without suspending when already running as <paramref name="loop"/>'s code, under its context, so it is cheap as the first line of a maybe-off-loop method. Being on its thread is not enough: another loop may share it.</summary>
    public static LoopAwaitable SwitchTo(this ILoop loop, AwaitLabel label = default) =>
        new(loop, label);

    /// <summary>Runs <paramref name="action"/> on the loop's next drain. Unlike a continuation it is dropped once the
    /// loop has stopped, since it expects the loop's thread and the pool would race it against teardown.</summary>
    public static void Defer(this ILoop loop, Action action, AwaitLabel label = default) =>
        loop.Post(RunOnLoop, new Deferred(loop, action), label);

    private static readonly Action<object?> RunOnLoop = static s =>
    {
        var deferred = CallbackState.As<Deferred>(s);
        if (deferred.Loop.IsOnLoop)
            deferred.Action();
    };

    private sealed record Deferred(ILoop Loop, Action Action);

    /// <summary>Completes once <paramref name="delay"/> has passed on the loop's clock, or at once when it is zero or less, <see cref="Timeout.InfiniteTimeSpan"/> included; throws <see cref="AbandonedException"/> when the loop stops first. Loop thread only.</summary>
    public static ValueTask Delay(this ILoop loop, TimeSpan delay, AwaitLabel label = default) =>
        DelaySource.Delay(loop, delay, label);
}

/// <summary>What <see cref="LoopAwaitables.SwitchTo"/> hands to <c>await</c>.</summary>
public readonly struct LoopAwaitable
{
    private readonly ILoop _loop;
    private readonly AwaitLabel _label;

    internal LoopAwaitable(ILoop loop, AwaitLabel label) => (_loop, _label) = (loop, label);

    /// <summary>Called by <c>await</c>.</summary>
    public Awaiter GetAwaiter() => new(_loop, _label);

    /// <summary>Called by <c>await</c>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion
    {
        private readonly ILoop _loop;
        private readonly AwaitLabel _label;

        internal Awaiter(ILoop loop, AwaitLabel label) => (_loop, _label) = (loop, label);

        /// <summary>Whether the caller already runs as the loop's code.</summary>
        public bool IsCompleted => _loop.Context.IsEntered;

        /// <summary>Lets the method go on, on the loop.</summary>
        /// <exception cref="AbandonedException">The loop stopped before the hop landed.</exception>
        // Post is total: a continuation queued past the stop resumes on the thread pool, not the loop.
        public void GetResult()
        {
            if (!_loop.IsOnLoop)
                throw new AbandonedException(
                    $"Loop '{_loop.Name}' stopped before the hop landed; the continuation will not run on it."
                );
        }

        /// <inheritdoc/>
        public void OnCompleted(Action continuation) =>
            UnsafeOnCompleted(
                ExecutionContext.Capture() is { } flowed
                    ? () => ExecutionContext.Run(flowed, _ => continuation(), null)
                    : continuation
            );

        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) =>
            _loop.Post(LoopAwaitables.RunAction, continuation, in _label);
    }
}
