namespace Tralys.Tasks.Testing;

/// <summary>A calendar and a monotonic clock that move only when told, and that wind back with the world they time.
/// Timers fire as the clock is moved past them, never on their own.</summary>
/// <param name="start">What the calendar reads first.</param>
public sealed class SteppedClock(DateTimeOffset start) : TimeProvider
{
    /// <summary>Where a world's clock starts, so no outcome depends on when the suite runs.</summary>
    public static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    readonly Lock _gate = new();
    readonly List<SteppedTimer> _armed = [];
    DateTimeOffset _now = start;

    /// <summary>Makes a clock that starts at <see cref="Epoch"/>.</summary>
    public SteppedClock()
        : this(Epoch) { }

    /// <summary>How far each read moves the clock on, so that a loop's budget runs out under a test that never steps it;
    /// none unless set.</summary>
    public TimeSpan AdvancePerRead { get; init; }

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow()
    {
        DateTimeOffset read;
        lock (_gate)
        {
            read = _now;
            _now += AdvancePerRead;
        }

        if (AdvancePerRead > TimeSpan.Zero)
            FireDue();
        return read;
    }

    /// <inheritdoc/>
    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    /// <inheritdoc/>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc/>
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    /// <summary>Timers set and not yet fired or disposed.</summary>
    public int ArmedTimers
    {
        get
        {
            lock (_gate)
                return _armed.Count;
        }
    }

    /// <summary>Moves the clock forward by <paramref name="by"/>, firing every timer it passes.</summary>
    public void Advance(TimeSpan by)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(by, TimeSpan.Zero);
        DateTimeOffset to;
        lock (_gate)
            to = _now + by;
        SetUtcNow(to);
    }

    /// <summary>Moves the clock forward to <paramref name="to"/>, firing every timer it passes.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="to"/> is earlier than now; only
    /// <see cref="Rewind"/> goes back.</exception>
    public void SetUtcNow(DateTimeOffset to)
    {
        lock (_gate)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(to, _now);
            _now = to;
        }

        FireDue();
    }

    /// <summary>Puts the clock back on <paramref name="to"/>, for a world rewound to what it held then. A timer still
    /// armed stays armed at the instant it was due.</summary>
    public void Rewind(DateTimeOffset to)
    {
        lock (_gate)
            _now = to;
    }

    /// <inheritdoc/>
    public override ITimer CreateTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period
    )
    {
        var timer = new SteppedTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    void FireDue()
    {
        while (NextDue() is { } timer)
            timer.Fire();
    }

    SteppedTimer? NextDue()
    {
        lock (_gate)
        {
            SteppedTimer? next = null;
            foreach (var timer in _armed)
                if (timer.Due <= _now && (next is null || timer.Due < next.Due))
                    next = timer;

            if (next is not null)
                next.Disarm();
            return next;
        }
    }

    sealed class SteppedTimer(SteppedClock clock, TimerCallback callback, object? state) : ITimer
    {
        TimeSpan _period;
        bool _disposed;

        public DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                if (_disposed)
                    return false;

                clock._armed.Remove(this);
                _period = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                    return true;

                Due = clock._now + dueTime;
                clock._armed.Add(this);
            }

            if (dueTime == TimeSpan.Zero)
                clock.FireDue();
            return true;
        }

        public void Disarm()
        {
            clock._armed.Remove(this);
            if (_period > TimeSpan.Zero && _period != Timeout.InfiniteTimeSpan)
            {
                Due += _period;
                clock._armed.Add(this);
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock._gate)
            {
                _disposed = true;
                clock._armed.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }
    }
}
