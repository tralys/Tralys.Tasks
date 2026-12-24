using System.Threading.Tasks.Sources;

namespace Tralys.Tasks;

/// <summary>A pooled single-consumption promise: rented under a label, its task handed out once and settled once by rental token; the awaiter's <c>GetResult</c> recycles it.</summary>
public abstract class PooledPromise<TSelf, T> : IValueTaskSource<T>, IPromiseNode
    where TSelf : PooledPromise<TSelf, T>, new()
{
    private PromiseCore<T> _core;
    private bool _taken;

    /// <summary>Called by the pool alone; code that wants a promise calls <see cref="RentHolder"/>.</summary>
    // A retired holder rests on version zero, so no rental may carry it.
    protected PooledPromise() => _core.Reset();

    /// <summary>The live rental's version; a handle naming an older one settles nothing.</summary>
    protected short Token { get; private set; }

    /// <summary>What the live rental was made under.</summary>
    public AwaitLabel Label => _core.Label;

    /// <summary>Takes a promise from the pool, pending and under <paramref name="label"/>. Whoever settles it keeps its <see cref="Token"/>.</summary>
    protected static TSelf RentHolder(in AwaitLabel label)
    {
        var holder = HolderPool<TSelf>.Rent();
        holder._core.Prepare(in label);
        holder.Token = holder._core.Version;
        return holder;
    }

    /// <summary>Version-gated like the settle path: a handle that outlived its rental latches nothing rather than refusing the current holder.</summary>
    protected internal void MarkTaken(short token)
    {
        if (token != _core.Version)
            throw new InvalidOperationException(
                $"Promise '{_core.Label.Name}' was consumed and recycled; this handle names rental "
                    + $"{token}, the source is on {_core.Version}."
            );

        if (_taken)
            throw new InvalidOperationException(
                $"Promise '{_core.Label.Name}' already handed out its task; a pooled promise "
                    + "carries one awaiter. Store the ValueTask rather than reading it twice."
            );

        _taken = true;
    }

    /// <summary>Hands out the rental's one task. Throws on a second call.</summary>
    protected internal ValueTask<T> TakeTask(short token)
    {
        MarkTaken(token);
        return new(this, token);
    }

    /// <summary>Completes the rental <paramref name="token"/> names. False when it was settled before, or has been consumed.</summary>
    protected internal bool TrySetResult(short token, T value) => _core.TrySetResult(token, value);

    /// <summary>Faults the rental <paramref name="token"/> names. False when it was settled before, or has been consumed.</summary>
    protected internal bool TrySetException(short token, Exception error) =>
        _core.TrySetException(token, error);

    /// <summary>Cancels the rental <paramref name="token"/> names. False when it was settled before, or has been consumed.</summary>
    protected internal bool TrySetCanceled(short token, CancellationToken cancellation) =>
        _core.TrySetCanceled(token, cancellation);

    /// <inheritdoc/>
    public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);

    /// <summary>Hands over the result and returns the promise to its pool. Called by <c>await</c>, once.</summary>
    /// <exception cref="InvalidOperationException">The rental is pending, or was consumed before.</exception>
    /// <exception cref="AbandonedException">The loop the await began on has stopped.</exception>
    public T GetResult(short token) => _core.Consume(this, token);

    /// <inheritdoc/>
    public void OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags
    ) => _core.OnCompleted(this, continuation, state, token, flags);

    /// <summary>Clears whatever the rental owns, ahead of the holder's return to its pool.</summary>
    protected virtual void OnRecycle() { }

    /// <summary>Returns the holder to its pool; called directly only for a rental no awaiter ever saw.</summary>
    protected void Recycle()
    {
        OnRecycle();
        _taken = false;
        if (_core.Reset())
            HolderPool<TSelf>.Return((TSelf)this);
    }

    void IPromiseNode.SettleContinuation() => _core.SettleContinuation(this);

    void IPromiseNode.InvokeContinuation() => _core.InvokeContinuation();

    void IPromiseNode.Recycle() => Recycle();
}
