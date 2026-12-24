using System.Runtime.ExceptionServices;

namespace Tralys.Tasks;

/// <summary>Runs every pump it is given on the thread that polls it, one pass each per <see cref="Poll"/>, and no
/// thread between polls: for a loop of its own that already runs on a cadence, such as a bot's frame, to carry the
/// pumps that would otherwise each want a thread. A pump that has stopped, or that a pass of its own ended, is told so
/// and let go. Any thread may start one.</summary>
/// <param name="faulted">Also hears what ended a pump, once the pump has.</param>
public sealed class PolledPumpHost(Action<Exception>? faulted = null) : IPumpHost
{
    readonly Lock _gate = new();
    readonly List<Run> _starting = [];
    readonly List<Run> _runs = [];
    int _isPolling;

    /// <summary>Whether it was given a hook that hears what ends a pump.</summary>
    public bool HearsFaults => faulted is not null;

    /// <inheritdoc/>
    public IPumpRun Start(IParkingPump pump) => Add(new Run(pump, pump.Exited));

    /// <inheritdoc/>
    public IPumpRun Start(IAwaitingPump pump) => Add(new Run(pump, pump.Exited));

    /// <summary>Polls a pump no production host runs, such as a test's in-memory wire. It is told nothing of its end,
    /// so what escapes its pass leaves <see cref="Poll"/>.</summary>
    public IPumpRun Add(IPump pump) => Add(new Run(pump, null));

    Run Add(Run run)
    {
        lock (_gate)
            _starting.Add(run);
        return run;
    }

    /// <summary>Whether every pump it was given has ended.</summary>
    public bool IsEmpty
    {
        get
        {
            lock (_gate)
                return _runs.Count == 0 && _starting.Count == 0;
        }
    }

    bool HasStarting
    {
        get
        {
            lock (_gate)
                return _starting.Count > 0;
        }
    }

    /// <summary>One pass over every pump, in the order they started. One that starts meanwhile waits for the next
    /// poll. What a pump throws as it is told of its end, or one taken with <see cref="Add(IPump)"/> from its pass,
    /// leaves the poll once every other has had its pass.</summary>
    /// <returns>Whether any pass moved anything, or a pump is waiting for its first.</returns>
    /// <exception cref="AggregateException">More than one threw; what only one threw leaves as it is.</exception>
    /// <exception cref="InvalidOperationException">A poll is under way, as when a pass polls the host that runs it.</exception>
    public bool Poll()
    {
        if (Interlocked.Exchange(ref _isPolling, 1) == 1)
            throw new InvalidOperationException("The host is being polled already.");

        try
        {
            return PollAll();
        }
        finally
        {
            Volatile.Write(ref _isPolling, 0);
        }
    }

    bool PollAll()
    {
        lock (_gate)
        {
            _runs.AddRange(_starting);
            _starting.Clear();
        }

        var moved = false;
        List<Exception>? thrown = null;
        foreach (var run in _runs)
        {
            try
            {
                moved |= run.Pump(faulted);
            }
            catch (Exception fault)
            {
                (thrown ??= []).Add(fault);
            }
        }

        lock (_gate)
            _runs.RemoveAll(static run => run.HasEnded);

        if (thrown is [var only])
            ExceptionDispatchInfo.Throw(only);
        if (thrown is not null)
            throw new AggregateException(thrown);

        return moved || HasStarting;
    }

    /// <summary>The pumps that keep <see cref="Poll"/> true: those whose last pass moved something, and those waiting for
    /// their first.</summary>
    public IEnumerable<string> Moving
    {
        get
        {
            lock (_gate)
                return
                [
                    .. _runs
                        .Where(static run => run.Moved)
                        .Concat(_starting)
                        .Select(static run => run.Name),
                ];
        }
    }

    sealed class Run(IPump pump, Action<Exception?>? exited) : IPumpRun
    {
        readonly Lock _passing = new();

        public int ThreadId { get; private set; }

        public bool Moved { get; private set; }

        public bool HasEnded { get; private set; }

        public string Name => pump.Name;

        public bool Join(TimeSpan timeout)
        {
            if (!_passing.TryEnter(timeout))
                return false;

            _passing.Exit();
            return true;
        }

        public bool Pump(Action<Exception>? faulted)
        {
            lock (_passing)
                return Pass(faulted);
        }

        bool Pass(Action<Exception>? faulted)
        {
            ThreadId = Environment.CurrentManagedThreadId;
            try
            {
                Moved = pump.PumpOnce();
                if (pump.Stopped)
                    End(null);
            }
            catch (Exception fault) when (exited is not null && !HasEnded)
            {
                Moved = true;
                try
                {
                    End(fault);
                }
                finally
                {
                    faulted?.Invoke(fault);
                }
            }
            finally
            {
                ThreadId = 0;
            }

            return Moved;
        }

        void End(Exception? fault)
        {
            HasEnded = true;
            exited?.Invoke(fault);
        }
    }
}
