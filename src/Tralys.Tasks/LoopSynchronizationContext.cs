namespace Tralys.Tasks;

/// <summary>Awaits on a loop thread find this as the current context and post back to the loop; one instance per loop, reference-identical for life.</summary>
public sealed class LoopSynchronizationContext(ILoop loop) : SynchronizationContext
{
    private static readonly Action<object?> RunPair = static state =>
    {
        var pair = CallbackState.As<PostedPair>(state);
        var callback = pair.Callback;
        var callbackState = pair.State;
        pair.Callback = PostedPair.Returned;
        pair.State = null;
        HolderPool<PostedPair>.Return(pair);
        callback(callbackState);
    };

    /// <summary>The loop it posts to.</summary>
    public ILoop Loop { get; } = loop;

    // The thread may be another loop's too: only the current context tells whose code runs.
    internal bool IsEntered => Current == this && Loop.IsOnLoop;

    /// <summary>Queues <paramref name="d"/> on the loop, under <see cref="TaskLabels.ContextPost"/>.</summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        var pair = HolderPool<PostedPair>.Rent();
        pair.Callback = d;
        pair.State = state;
        Loop.Post(RunPair, pair, in TaskLabels.ContextPost);
    }

    /// <summary>Runs <paramref name="d"/> at once on the loop, and throws anywhere else rather than block: so a <see cref="CancellationToken"/> callback registered to use this context has to be cancelled from the loop.</summary>
    public override void Send(SendOrPostCallback d, object? state)
    {
        if (!Loop.IsOnLoop)
            throw new InvalidOperationException(
                $"Send would block a foreign thread on loop '{Loop.Name}'; post instead."
            );

        using (new ContextScope(this))
            d(state);
    }

    /// <summary>Itself: awaits compare contexts by reference.</summary>
    public override SynchronizationContext CreateCopy() => this;

    private sealed class PostedPair
    {
        public static readonly SendOrPostCallback Returned = static _ =>
            throw new InvalidOperationException(
                "A posted pair ran after it went back to its pool."
            );

        public SendOrPostCallback Callback = Returned;
        public object? State;
    }
}
