using System.Threading.Tasks.Sources;

namespace Tralys.Tasks;

/// <summary>Allocation-free promise for one round trip; the awaiter's <c>GetResult</c> recycles the source, so the task is awaited exactly once.</summary>
public sealed class PromiseSource<T> : PooledPromise<PromiseSource<T>, T>, IValueTaskSource
{
    /// <summary>Takes a pending promise from the pool.</summary>
    /// <param name="label">What the await counts under in the loop's metrics.</param>
    public static Promise<T> Rent(AwaitLabel label = default)
    {
        var source = RentSource(in label, out short token);
        return new Promise<T>(source, token);
    }

    internal static PromiseSource<T> RentSource(in AwaitLabel label, out short token)
    {
        var source = RentHolder(in label);
        token = source.Token;
        return source;
    }

    void IValueTaskSource.GetResult(short token) => GetResult(token);
}

/// <summary>Rents the void-result <see cref="Promise"/>.</summary>
public static class PromiseSource
{
    /// <inheritdoc cref="PromiseSource{T}.Rent"/>
    public static Promise Rent(AwaitLabel label = default)
    {
        var source = PromiseSource<Nothing>.RentSource(in label, out short token);
        return new Promise(source, token);
    }
}

/// <summary>One rental with its token, so a producer that outlived its promise completes nothing rather than settling the next renter.</summary>
public readonly struct Promise<T>
{
    private readonly PromiseSource<T> _source;
    private readonly short _token;
    private readonly AwaitLabel _label;

    internal Promise(PromiseSource<T> source, short token)
    {
        _source = source;
        _token = token;
        _label = source.Label;
    }

    /// <summary>Hands out this rental's one task. Throws on a second call. Awaited on a loop, it resumes there; awaited on none, on whichever thread settles the promise.</summary>
    public ValueTask<T> TakeTask() => _source.TakeTask(_token);

    /// <summary>What this rental was made under, still so once it was consumed.</summary>
    public AwaitLabel Label => _label;

    /// <summary>Throws once the rental was consumed and recycled, like any stale-token access.</summary>
    public ValueTaskSourceStatus Status => _source.GetStatus(_token);

    /// <summary>Completes the promise, from any thread. False when it was settled before, or has been consumed.</summary>
    public bool TrySetResult(T value) => _source.TrySetResult(_token, value);

    /// <summary>Has the await throw <paramref name="error"/>. False when the promise was settled before, or has been consumed.</summary>
    public bool TrySetException(Exception error) => _source.TrySetException(_token, error);

    /// <summary>Has the await throw an <see cref="OperationCanceledException"/> that carries <paramref name="cancellation"/>. False when the promise was settled before, or has been consumed.</summary>
    public bool TrySetCanceled(CancellationToken cancellation = default) =>
        _source.TrySetCanceled(_token, cancellation);
}

/// <inheritdoc cref="Promise{T}"/>
public readonly struct Promise
{
    private readonly PromiseSource<Nothing> _source;
    private readonly short _token;
    private readonly AwaitLabel _label;

    internal Promise(PromiseSource<Nothing> source, short token)
    {
        _source = source;
        _token = token;
        _label = source.Label;
    }

    /// <inheritdoc cref="Promise{T}.TakeTask"/>
    public ValueTask TakeTask()
    {
        _source.MarkTaken(_token);
        return new(_source, _token);
    }

    /// <inheritdoc cref="Promise{T}.Label"/>
    public AwaitLabel Label => _label;

    /// <inheritdoc cref="Promise{T}.Status"/>
    public ValueTaskSourceStatus Status => _source.GetStatus(_token);

    /// <inheritdoc cref="Promise{T}.TrySetResult"/>
    public bool TrySetResult() => _source.TrySetResult(_token, default);

    /// <inheritdoc cref="Promise{T}.TrySetException"/>
    public bool TrySetException(Exception error) => _source.TrySetException(_token, error);

    /// <inheritdoc cref="Promise{T}.TrySetCanceled"/>
    public bool TrySetCanceled(CancellationToken cancellation = default) =>
        _source.TrySetCanceled(_token, cancellation);
}
