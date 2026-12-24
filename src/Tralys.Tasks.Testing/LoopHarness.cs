namespace Tralys.Tasks.Testing;

/// <summary>Wraps one loop implementation so the contract can drive it without knowing how it is pumped or stopped.</summary>
public abstract class LoopHarness : IDisposable
{
    /// <summary>The loop under test, the same one for the harness's life.</summary>
    public abstract ILoop Loop { get; }

    /// <summary>Runs everything the loop has admitted so far, then returns.</summary>
    public abstract void Pump();

    /// <summary>Stops and drains to quiescence. Terminal, idempotent, and callable from two threads at once, as real hosts stop from several places.</summary>
    public abstract void Stop();

    /// <summary>Shrinks the drain budget so the exhaustion case runs in test time; false when the loop has no budget, skipping the case.</summary>
    public abstract bool TrySetDrainBudget(TimeSpan budget);

    /// <summary>Moves the clock the loop's timers are due on; a timer it makes due has fired once <see cref="Pump"/> returns.</summary>
    public abstract void Advance(TimeSpan by);

    /// <summary>The loop runs on its own thread, so a case must not pump it past a stop.</summary>
    public virtual bool PumpsItself => false;

    /// <summary>Runs after the case, whether the loop was stopped or not: end its thread here if it has one.</summary>
    public virtual void Dispose() { }
}

/// <summary>Counts how often a posted continuation ran. Safe to post from several threads at once.</summary>
internal sealed class LoopProbe
{
    public static readonly Action<object?> Callback = static s =>
        CallbackState.As<LoopProbe>(s).Mark();

    private int _ran;

    public int Ran => Volatile.Read(ref _ran);

    private void Mark() => Interlocked.Increment(ref _ran);
}

/// <summary>Counts runs like <see cref="LoopProbe"/>, and notices two of them overlapping.</summary>
internal sealed class LoopOverlapProbe
{
    public static readonly Action<object?> Callback = static s =>
        CallbackState.As<LoopOverlapProbe>(s).Enter();

    public static readonly Action<object?> HoldingCallback = static s =>
        CallbackState.As<LoopOverlapProbe>(s).Hold();

    private static readonly TimeSpan HoldLimit = TimeSpan.FromMilliseconds(250);

    private int _active;
    private int _ran;
    private int _overlapped;

    public int Ran => Volatile.Read(ref _ran);

    public bool Overlapped => Volatile.Read(ref _overlapped) == 1;

    public ManualResetEventSlim IsHeld { get; } = new();

    private void Hold()
    {
        Interlocked.Increment(ref _active);
        IsHeld.Set();
        SpinWait.SpinUntil(() => Overlapped, HoldLimit);
        Interlocked.Increment(ref _ran);
        Interlocked.Decrement(ref _active);
    }

    private void Enter()
    {
        if (Interlocked.Increment(ref _active) > 1)
            Volatile.Write(ref _overlapped, 1);

        // Widens the window; an overlap one instruction wide is one no run would catch.
        Thread.SpinWait(200);

        Interlocked.Increment(ref _ran);
        Interlocked.Decrement(ref _active);
    }
}

/// <summary>Counts how an armed timer was settled.</summary>
internal sealed class TimerProbe : ILoopTimer
{
    private int _fired;
    private int _canceled;

    public int Fired => Volatile.Read(ref _fired);

    public int Canceled => Volatile.Read(ref _canceled);

    public int Settled => Fired + Canceled;

    public void Fire() => Interlocked.Increment(ref _fired);

    public void Cancel() => Interlocked.Increment(ref _canceled);
}

/// <summary>A <see cref="LoopContract"/> case that the implementation under test did not honour.</summary>
public sealed class LoopContractException(string message) : Exception(message);
