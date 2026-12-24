using System.Runtime.CompilerServices;

namespace Tralys.Tasks;

/// <summary>Ties an await to the life of its subject, so the code after it never runs for one that has gone.</summary>
public static class Guard
{
    [ThreadStatic]
    private static bool t_isKeepingResults;

    /// <summary>Throws <see cref="AbandonedException"/> at resume when <paramref name="guard"/> died, or the loop the await began on has stopped, so the code after never runs.</summary>
    public static GuardedAwaitable While(this ValueTask task, IAlive guard) => new(task, guard);

    /// <inheritdoc cref="While(ValueTask, IAlive)"/>
    public static GuardedAwaitable<T> While<T>(this ValueTask<T> task, IAlive guard) =>
        new(task, guard);

    /// <summary>Reports liveness as a value rather than throwing, so a result that already landed is still the caller's to settle: await one that has to be released this way. Once the loop the await began on has stopped, the result is still handed over, off the loop and never as alive, but only from a promise's own task; an async method in between has been abandoned itself.</summary>
    public static SurvivingAwaitable<T> Surviving<T>(this ValueTask<T> task, IAlive guard) =>
        new(task, guard);

    internal static bool IsKeepingResults => t_isKeepingResults;

    internal static AbandonedException Missed(ILoop loop) =>
        new($"Loop '{loop.Name}' stopped before the await landed; the code after it will not run.");

    internal static void ThrowIfDead(IAlive guard, in CapturedContext home)
    {
        if (home.Missed is { } loop)
            throw Missed(loop);
        if (!guard.IsAlive)
            throw new AbandonedException();
    }

    internal static T Keep<T>(in ValueTaskAwaiter<T> landed)
    {
        t_isKeepingResults = true;
        try
        {
            return landed.GetResult();
        }
        finally
        {
            t_isKeepingResults = false;
        }
    }
}

/// <summary>What <see cref="Guard.While(ValueTask, IAlive)"/> hands to <c>await</c>.</summary>
public readonly struct GuardedAwaitable
{
    private readonly ValueTask _task;
    private readonly IAlive _guard;

    internal GuardedAwaitable(ValueTask task, IAlive guard) => (_task, _guard) = (task, guard);

    /// <summary>Called by <c>await</c>.</summary>
    public Awaiter GetAwaiter() => new(_task.GetAwaiter(), _guard);

    /// <summary>Called by <c>await</c>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion
    {
        private readonly ValueTaskAwaiter _inner;
        private readonly IAlive _guard;
        private readonly CapturedContext _home = CapturedContext.Current;

        internal Awaiter(ValueTaskAwaiter inner, IAlive guard) => (_inner, _guard) = (inner, guard);

        /// <summary>Whether the task has already completed.</summary>
        public bool IsCompleted => _inner.IsCompleted;

        /// <summary>Lets the method go on while the subject is alive.</summary>
        /// <exception cref="AbandonedException">The subject died, or the loop the await began on has stopped.</exception>
        public void GetResult()
        {
            _inner.GetResult();
            Guard.ThrowIfDead(_guard, in _home);
        }

        /// <inheritdoc/>
        public void OnCompleted(Action continuation) => _inner.OnCompleted(continuation);

        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) =>
            _inner.UnsafeOnCompleted(continuation);
    }
}

/// <summary>A result that landed, and whether the guarded subject was still there when it did.</summary>
/// <param name="Value">The result, the caller's to use or to release.</param>
/// <param name="Alive">False once the subject has gone, or the loop the await began on has stopped.</param>
public readonly record struct Survival<T>(T Value, bool Alive);

/// <summary>What <see cref="Guard.Surviving{T}(ValueTask{T}, IAlive)"/> hands to <c>await</c>.</summary>
public readonly struct SurvivingAwaitable<T>
{
    private readonly ValueTask<T> _task;
    private readonly IAlive _guard;

    internal SurvivingAwaitable(ValueTask<T> task, IAlive guard) => (_task, _guard) = (task, guard);

    /// <summary>Called by <c>await</c>.</summary>
    public Awaiter GetAwaiter() => new(_task.GetAwaiter(), _guard);

    /// <summary>Called by <c>await</c>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion
    {
        private readonly ValueTaskAwaiter<T> _inner;
        private readonly IAlive _guard;
        private readonly CapturedContext _home = CapturedContext.Current;

        internal Awaiter(ValueTaskAwaiter<T> inner, IAlive guard) =>
            (_inner, _guard) = (inner, guard);

        /// <summary>Whether the task has already completed.</summary>
        public bool IsCompleted => _inner.IsCompleted;

        /// <summary>The result, and whether the subject is still there to use it.</summary>
        public Survival<T> GetResult() =>
            new(Guard.Keep(_inner), _home.Missed is null && _guard.IsAlive);

        /// <inheritdoc/>
        public void OnCompleted(Action continuation) => _inner.OnCompleted(continuation);

        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) =>
            _inner.UnsafeOnCompleted(continuation);
    }
}

/// <summary>What <see cref="Guard.While{T}(ValueTask{T}, IAlive)"/> hands to <c>await</c>.</summary>
public readonly struct GuardedAwaitable<T>
{
    private readonly ValueTask<T> _task;
    private readonly IAlive _guard;

    internal GuardedAwaitable(ValueTask<T> task, IAlive guard) => (_task, _guard) = (task, guard);

    /// <summary>Called by <c>await</c>.</summary>
    public Awaiter GetAwaiter() => new(_task.GetAwaiter(), _guard);

    /// <summary>Called by <c>await</c>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion
    {
        private readonly ValueTaskAwaiter<T> _inner;
        private readonly IAlive _guard;
        private readonly CapturedContext _home = CapturedContext.Current;

        internal Awaiter(ValueTaskAwaiter<T> inner, IAlive guard) =>
            (_inner, _guard) = (inner, guard);

        /// <summary>Whether the task has already completed.</summary>
        public bool IsCompleted => _inner.IsCompleted;

        /// <summary>The task's result, while the subject is alive.</summary>
        /// <exception cref="AbandonedException">The subject died, or the loop the await began on has stopped.</exception>
        public T GetResult()
        {
            var result = _inner.GetResult();
            Guard.ThrowIfDead(_guard, in _home);
            return result;
        }

        /// <inheritdoc/>
        public void OnCompleted(Action continuation) => _inner.OnCompleted(continuation);

        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) =>
            _inner.UnsafeOnCompleted(continuation);
    }
}
