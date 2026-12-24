using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;

namespace Tralys.Tasks;

/// <summary>The two dispatch steps a pooled promise's holder exposes to the shared trampolines.</summary>
internal interface IPromiseNode
{
    /// <summary>Runs on whichever thread completed the promise.</summary>
    void SettleContinuation();

    /// <summary>Runs where the continuation belongs — inline, or on the captured loop.</summary>
    void InvokeContinuation();

    /// <summary>Returns the holder to its pool, after whatever cleanup that rental owns.</summary>
    void Recycle();
}

internal static class PromiseDispatch
{
    public static readonly Action<object?> Settle = static s =>
        CallbackState.As<IPromiseNode>(s).SettleContinuation();

    public static readonly Action<object?> Resume = static s =>
        CallbackState.As<IPromiseNode>(s).InvokeContinuation();

    public static readonly SendOrPostCallback ResumeOnContext = static s =>
        CallbackState.As<IPromiseNode>(s).InvokeContinuation();
}

/// <summary>Captures the scheduling context itself, as the stock path allocates a closure per completion; a foreign context is posted to unless it is the current one, and any home once the stack runs short.</summary>
internal struct PromiseCore<T>
{
    private const int ClaimedBit = 1 << 16;
    private const int ConsumedBit = 1 << 17;

    private ManualResetValueTaskSourceCore<T> _core;
    private CapturedContext _home;
    private Action<object?>? _continuation;
    private object? _continuationState;
    private ExecutionContext? _flowed;
    private ILoop? _missed;
    private int _claim;
    private AwaitLabel _label;

    public readonly AwaitLabel Label => _label;

    public short Version => _core.Version;

    /// <summary>Call once per rental, before the promise is handed out.</summary>
    public void Prepare(in AwaitLabel label) => _label = label.OrUnlabeled;

    public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);

    /// <summary>Reads, then recycles; status is asked before the read, since recycling a pending promise hands its producer someone else's. A result whose await lost its loop is thrown away for an <see cref="AbandonedException"/>, unless a survivor asks for it.</summary>
    public T Consume(IPromiseNode holder, short token)
    {
        bool consumable = _core.GetStatus(token) != ValueTaskSourceStatus.Pending;
        if (consumable && !TryConsume(token))
            throw new InvalidOperationException(
                "A promise's result is being read by another await; a pooled promise carries one. "
                    + "Call .Preserve() before awaiting a ValueTask twice."
            );

        var missed = _missed;

        try
        {
            var result = _core.GetResult(token);
            if (missed is not null && !Guard.IsKeepingResults)
                throw Guard.Missed(missed);

            return result;
        }
        finally
        {
            if (consumable)
                holder.Recycle();
        }
    }

    public void OnCompleted(
        IPromiseNode owner,
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags
    )
    {
        // Both gates before publishing: the inner core checks them too, but only after a second awaiter overwrote the first's continuation.
        if (token != _core.Version)
            throw Misuse(
                $"Promise '{_label.Name}' names rental {token}; the source is on {_core.Version}."
            );

        if (Interlocked.CompareExchange(ref _continuation, continuation, null) is not null)
            throw Misuse(
                $"Promise '{_label.Name}' already has an awaiter; a pooled promise carries one. "
                    + "Call .Preserve() before awaiting a ValueTask twice."
            );

        if ((flags & ValueTaskSourceOnCompletedFlags.UseSchedulingContext) != 0)
            _home = CapturedContext.Current;
        if ((flags & ValueTaskSourceOnCompletedFlags.FlowExecutionContext) != 0)
            _flowed = ExecutionContext.Capture();

        _continuationState = state;
        _core.OnCompleted(
            PromiseDispatch.Settle,
            owner,
            token,
            ValueTaskSourceOnCompletedFlags.None
        );
    }

    // A compiled await rethrows this on a pool thread past every catch, so the sink hears it first.
    private readonly InvalidOperationException Misuse(string message)
    {
        var error = new InvalidOperationException(message);
        AsyncFaults.Report(error, "PromiseCore.OnCompleted", _label);
        return error;
    }

    public void SettleContinuation(IPromiseNode owner)
    {
        var home = _home;
        // What resumes may settle the next promise from inside this call, and so on down the stack.
        if (home.IsHere && RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            InvokeContinuation();
            return;
        }

        var label = _label;
        home.Post(PromiseDispatch.Resume, PromiseDispatch.ResumeOnContext, owner, in label);
    }

    public void InvokeContinuation()
    {
        var continuation =
            _continuation
            ?? throw new InvalidOperationException(
                $"Promise '{_label.Name}' settled before an awaiter registered its continuation."
            );
        var state = _continuationState;
        var flowed = _flowed;
        _missed = _home.Missed;
        _continuation = null;
        _continuationState = null;
        _flowed = null;
        _home = default;

        if (flowed is null)
            continuation(state);
        else
            RunFlowed(flowed, continuation, state);
    }

    private static void RunFlowed(
        ExecutionContext flowed,
        Action<object?> continuation,
        object? state
    ) => ExecutionContext.Run(flowed, _ => continuation(state), null);

    public bool TrySetResult(short token, T value)
    {
        if (!TryClaim(token))
            return false;

        _core.SetResult(value);
        return true;
    }

    public bool TrySetException(short token, Exception error)
    {
        // Ahead of the claim, which nobody could settle after a throw.
        ArgumentNullException.ThrowIfNull(error);

        if (!TryClaim(token))
            return false;

        _core.SetException(error);
        return true;
    }

    public bool TrySetCanceled(short token, CancellationToken cancellation = default)
    {
        if (!TryClaim(token))
            return false;

        _core.SetException(new OperationCanceledException(cancellation));
        return true;
    }

    // The version is the gate, so there is no window between checking it and holding it.
    private bool TryClaim(short token)
    {
        int open = (ushort)token;
        return Interlocked.CompareExchange(ref _claim, open | ClaimedBit, open) == open;
    }

    // Two readers would each return the holder to a pool, and the next two rents would share it.
    private bool TryConsume(short token)
    {
        int settled = (ushort)token | ClaimedBit;
        return Interlocked.CompareExchange(ref _claim, settled | ConsumedBit, settled) == settled;
    }

    /// <summary>False once the rental token has wrapped: a first-rental handle would pass the gate again.</summary>
    public bool Reset()
    {
        _core.Reset();
        _continuation = null;
        _continuationState = null;
        _flowed = null;
        _missed = null;
        _home = default;
        _label = default;

        // Releases the reset core along with the reopened gate.
        Volatile.Write(ref _claim, (ushort)_core.Version);
        return _core.Version != 0;
    }
}
