using System.Threading.Tasks.Sources;

namespace Tralys.Tasks;

/// <summary>A delay on a loop's own clock, settled exactly once: fired when due, cancelled at shutdown rather than fired early.</summary>
internal sealed class DelaySource
    : PooledPromise<DelaySource, Nothing>,
        IValueTaskSource,
        ILoopTimer
{
    public static ValueTask Delay(ILoop loop, TimeSpan delay, AwaitLabel label = default)
    {
        if (delay <= TimeSpan.Zero)
            return ValueTask.CompletedTask;

        var source = RentHolder(in label);
        short token = source.Token;

        try
        {
            loop.PostAfter(delay, source, in label);
        }
        catch
        {
            source.Recycle();
            throw;
        }

        return new ValueTask(source, token);
    }

    void ILoopTimer.Fire() => TrySetResult(Token, default);

    void ILoopTimer.Cancel() =>
        TrySetException(
            Token,
            new AbandonedException("The loop stopped before the delay elapsed.")
        );

    void IValueTaskSource.GetResult(short token) => GetResult(token);
}
