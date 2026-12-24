using System.Runtime.ExceptionServices;
using Work = (System.Action<object?> Callback, object? State);

namespace Tralys.Tasks.Testing;

/// <summary>A threadless loop: only <c>Pump</c> runs continuations, under the loop's context, so a test can assert exactly when a resume happened. The thread that last pumped, advanced or entered it is on it until it has stopped, and before any has, the one that made it.</summary>
public sealed class FakeLoop : ILoop
{
    private static readonly Action<object?> FireTimer = static s =>
        CallbackState.As<ILoopTimer>(s).Fire();

    private static readonly Action<object?> CancelTimer = static s =>
        Cancel(CallbackState.As<ILoopTimer>(s));

    private readonly Lock _gate = new();
    private readonly Lock _driving = new();
    private readonly Queue<Work> _pending = [];
    private readonly List<(TimeSpan DueAt, ILoopTimer Timer)> _timed = [];
    private readonly List<string> _postedLabels = [];
    private int _owner = Environment.CurrentManagedThreadId;
    private TimeSpan _now;
    private bool _stopping;
    private bool _stopped;

    /// <summary>Makes a loop with nothing queued, on the calling thread, its clock at zero.</summary>
    public FakeLoop() => Context = new LoopSynchronizationContext(this);

    /// <summary>Always "Fake".</summary>
    public string Name => "Fake";

    /// <inheritdoc/>
    public LoopSynchronizationContext Context { get; }

    /// <summary>Forces <see cref="IsOnLoop"/> false so a test can exercise the hop.</summary>
    public bool PretendOffLoop { get; set; }

    /// <inheritdoc/>
    public bool IsOnLoop =>
        !PretendOffLoop
        && !_stopped
        && Environment.CurrentManagedThreadId == Volatile.Read(ref _owner);

    /// <summary>How many posts it has been given, those after its stop included.</summary>
    public int PostCount
    {
        get
        {
            lock (_gate)
                return _postedLabels.Count;
        }
    }

    /// <summary>The label of every post so far, in order.</summary>
    public IReadOnlyList<string> PostedLabels
    {
        get
        {
            lock (_gate)
                return [.. _postedLabels];
        }
    }

    /// <summary>How many posts wait for the next pump.</summary>
    public int Pending
    {
        get
        {
            lock (_gate)
                return _pending.Count;
        }
    }

    /// <summary>How many timers have neither fired nor been cancelled.</summary>
    public int ArmedTimers
    {
        get
        {
            lock (_gate)
                return _timed.Count;
        }
    }

    /// <summary>Queues <paramref name="continuation"/> for the next pump; once stopped, runs it on the calling thread at once.</summary>
    public void Post(Action<object?> continuation, object? state, in AwaitLabel label)
    {
        lock (_gate)
        {
            _postedLabels.Add(label.Name);

            if (!_stopped)
            {
                _pending.Enqueue((continuation, state));
                return;
            }
        }

        // The post-stop tail of the total-post contract; a real loop falls back to the pool.
        continuation(state);
    }

    /// <summary>Arms <paramref name="timer"/> on the clock <see cref="Advance"/> moves.</summary>
    public void PostAfter(TimeSpan delay, ILoopTimer timer, in AwaitLabel label)
    {
        lock (_gate)
        {
            if (!_stopping)
            {
                var dueAt = delay < TimeSpan.MaxValue - _now ? _now + delay : TimeSpan.MaxValue;
                _timed.Insert(_timed.FindLastIndex(t => t.DueAt <= dueAt) + 1, (dueAt, timer));
                return;
            }
        }

        Cancel(timer);
    }

    private static void Cancel(ILoopTimer timer)
    {
        try
        {
            timer.Cancel();
        }
        catch (Exception e)
        {
            AsyncFaults.Report(e, "fake-loop-timer-cancel", default);
        }
    }

    /// <summary>Runs everything queued so far. Work queued by a continuation waits for the next pump. What the first of them throws leaves once all have run.</summary>
    /// <returns>How many ran.</returns>
    public int Pump()
    {
        var ran = 0;
        ExceptionDispatchInfo? first = null;
        lock (_driving)
            using (EnterLoop())
                for (var left = Pending; left > 0 && TryTake(out var one); left--)
                {
                    ran++;
                    Run(one, ref first);
                }

        first?.Throw();
        return ran;
    }

    /// <summary>Moves the loop's clock on by <paramref name="elapsed"/>, firing every timer it reaches, the earliest first.</summary>
    /// <returns>How many fired.</returns>
    public int Advance(TimeSpan elapsed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        int left;
        lock (_gate)
        {
            _now += elapsed;
            left = _timed.Count(t => t.DueAt <= _now);
        }

        var fired = 0;
        ExceptionDispatchInfo? first = null;
        lock (_driving)
            using (EnterLoop())
                for (; left > 0 && TryTakeDue(out var one); left--)
                {
                    fired++;
                    Run(one, ref first);
                }

        first?.Throw();
        return fired;
    }

    /// <summary>Stops, draining queued work to quiescence and cancelling armed timers.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_stopping)
                return;

            _stopping = true;
        }

        ExceptionDispatchInfo? first = null;
        lock (_driving)
            using (EnterLoop())
                while (TryTakeLast(out var one))
                    Run(one, ref first);

        first?.Throw();
    }

    private static void Run(Work one, ref ExceptionDispatchInfo? first)
    {
        try
        {
            one.Callback(one.State);
        }
        catch (Exception e)
        {
            first ??= ExceptionDispatchInfo.Capture(e);
        }
    }

    private bool TryTake(out Work one)
    {
        lock (_gate)
            return _pending.TryDequeue(out one);
    }

    private bool TryTakeDue(out Work one)
    {
        lock (_gate)
            return TryTakeTimer(_now, FireTimer, out one);
    }

    // Closes in the step that finds nothing left, or a post in between would never run.
    private bool TryTakeLast(out Work one)
    {
        lock (_gate)
        {
            if (
                _pending.TryDequeue(out one)
                || TryTakeTimer(TimeSpan.MaxValue, CancelTimer, out one)
            )
                return true;

            _stopped = true;
            return false;
        }
    }

    private bool TryTakeTimer(TimeSpan until, Action<object?> settle, out Work one)
    {
        if (_timed.Count == 0 || _timed[0].DueAt > until)
        {
            one = default;
            return false;
        }

        one = (settle, _timed[0].Timer);
        _timed.RemoveAt(0);
        return true;
    }

    /// <summary>Installs the loop's context on this thread until disposed. Never await inside the scope — nothing pumps.</summary>
    public OnLoopScope EnterLoop()
    {
        Volatile.Write(ref _owner, Environment.CurrentManagedThreadId);
        return new(Context);
    }

    /// <summary>The time a thread spends on the loop; see <see cref="EnterLoop"/>.</summary>
    public readonly struct OnLoopScope : IDisposable
    {
        private readonly SynchronizationContext? _previous;

        internal OnLoopScope(SynchronizationContext context)
        {
            _previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
        }

        /// <summary>Puts back the context the thread had before.</summary>
        public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
    }
}
