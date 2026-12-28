using System.Runtime.CompilerServices;

namespace Tralys.Tasks;

/// <summary>A pass that falls due every <see cref="Interval"/> on the clock it is given. A threaded host waits each
/// interval out on the thread pool, as a periodic timer would; a stepped host runs the pass once the clock it steps
/// has come to it, and one pass for all the clock went past at once.</summary>
public sealed class PeriodicPump
{
    private static readonly TimeSpan LongestTimer = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly TimeProvider _time;
    private readonly Action _pass;
    private readonly Action<Exception>? _faulted;
    private readonly TimeSpan _period;
    private readonly CancellationTokenSource _stopping = new();
    private PeriodicTimer? _timer;
    private IPumpRun? _run;
    private int _started;
    private bool _isHeard;
    private long _startedAt;
    private TimeSpan _dueAt;
    private bool _ticked;

    /// <summary>Makes a pump that runs nothing until <see cref="Start"/>.</summary>
    /// <param name="name">Names the pump in a host's reports, and in the fault that ends it.</param>
    /// <param name="interval">Zero for a pass at every poll that finds the clock moved on; a host that waits it out waits whole milliseconds, rounded up, and one at least. No more than a timer can wait, which is some 49 days.</param>
    /// <param name="time">The clock the interval is measured on.</param>
    /// <param name="pass">Runs on the host's thread each time the interval comes round. What escapes it ends the
    /// pump, so a pass that must keep going catches its own.</param>
    /// <param name="faulted">Hears what ended the pump; unset, the sink of <see cref="AsyncFaults"/> does, a cancellation
    /// included, unless the host hears it itself (<see cref="IPumpHost.HearsFaults"/>).</param>
    public PeriodicPump(
        string name,
        TimeSpan interval,
        TimeProvider time,
        Action pass,
        Action<Exception>? faulted = null
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(interval, LongestTimer);

        Name = name;
        Interval = interval;
        _period = interval > TimeSpan.Zero ? interval : TimeSpan.FromTicks(1);
        _time = time;
        _pass = pass;
        _faulted = faulted;
    }

    /// <summary>What the pump was named when it was made.</summary>
    public string Name { get; }

    /// <summary>How far apart its passes fall due.</summary>
    public TimeSpan Interval { get; }

    /// <summary>Whether it was stopped, or a fault ended it.</summary>
    public bool Stopped => _stopping.IsCancellationRequested;

    /// <summary>Starts the pump's loop on <paramref name="host"/>; the first pass falls due an interval from
    /// now.</summary>
    /// <exception cref="InvalidOperationException">It was started before; a pump runs once.</exception>
    public void Start(IPumpHost host)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            throw new InvalidOperationException($"Pump '{Name}' was already started.");

        _startedAt = _time.GetTimestamp();
        _dueAt = Interval;
        _isHeard = host.HearsFaults;
        Volatile.Write(ref _run, host.Start(new Loop(this)));
    }

    /// <summary>Ends the pump: no pass runs from here on, and its loop ends at the wait it is in.</summary>
    /// <returns>Whether the loop ended within <paramref name="joinTimeout"/>, as <see cref="IPumpRun.Join"/> says it;
    /// false at once while <see cref="Start"/> has yet to return, true for a pump never started.</returns>
    public bool Stop(TimeSpan joinTimeout)
    {
        _stopping.Cancel();
        return Volatile.Read(ref _run)?.Join(joinTimeout) ?? Volatile.Read(ref _started) == 0;
    }

    private bool PumpOnce()
    {
        if (_stopping.IsCancellationRequested)
            return false;

        // The tick is trusted over the clock: a timer can fire a hair before the timestamp says it is due.
        var elapsed = _time.GetElapsedTime(_startedAt);
        if (!_ticked && elapsed < _dueAt)
            return false;

        var overrun = _ticked ? TimeSpan.Zero : TimeSpan.FromTicks(elapsed.Ticks % _period.Ticks);
        _ticked = false;
        _dueAt = elapsed - overrun + _period;
        _pass();
        return true;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> WaitAsync()
    {
        // A timer drops the fraction of a millisecond, and would come too often.
        _timer ??= new PeriodicTimer(
            TimeSpan.FromMilliseconds(Math.Ceiling(_period.TotalMilliseconds)),
            _time
        );
        try
        {
            _ticked = await _timer.WaitForNextTickAsync(_stopping.Token).OnAnyThread();
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        return _ticked;
    }

    private void Exited(Exception? fault)
    {
        _stopping.Cancel();
        _timer?.Dispose();

        if (fault is null)
            return;

        if (_faulted is not null)
            _faulted(fault);
        // Past the count of benign ones: a cancellation that ends a pump ends it for good.
        else if (!_isHeard)
            AsyncFaults.Deliver(fault, Name, default);
    }

    // Apart from the pump, or a host could be handed one whose own Start never ran.
    private sealed class Loop(PeriodicPump pump) : IAwaitingPump
    {
        public string Name => pump.Name;

        public bool Stopped => pump.Stopped;

        public bool PumpOnce() => pump.PumpOnce();

        public ValueTask<bool> WaitAsync() => pump.WaitAsync();

        public void Exited(Exception? fault) => pump.Exited(fault);
    }
}
