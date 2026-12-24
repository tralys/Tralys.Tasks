using System.Diagnostics;
using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

[NotInParallel(FaultSink.IsolationKey)]
public class LoopContractTests
{
    public enum Flaw
    {
        None,
        LosesWorkBehindAThrow,
        StrandsTimersBehindACancelThatThrows,
        StrandsTimersBehindAFireThatThrows,
        FiresTimersOutsideItsContext,
        CancelsTimersOutsideItsContext,
        DropsWorkPastItsBudget,
        StrandsTimersPastItsBudget,
        RunsTheNewestFirst,
        SaysEveryThreadIsOnIt,
        DrainsBesideAPump,
    }

    [Test]
    public void A_sound_loop_honours_the_contract() =>
        LoopContract.Verify(static () => new Harness(Flaw.None));

    [Test]
    [Arguments(Flaw.LosesWorkBehindAThrow)]
    [Arguments(Flaw.StrandsTimersBehindACancelThatThrows)]
    [Arguments(Flaw.StrandsTimersBehindAFireThatThrows)]
    [Arguments(Flaw.FiresTimersOutsideItsContext)]
    [Arguments(Flaw.CancelsTimersOutsideItsContext)]
    [Arguments(Flaw.DropsWorkPastItsBudget)]
    [Arguments(Flaw.StrandsTimersPastItsBudget)]
    [Arguments(Flaw.RunsTheNewestFirst)]
    [Arguments(Flaw.SaysEveryThreadIsOnIt)]
    [Arguments(Flaw.DrainsBesideAPump)]
    public async Task The_same_loop_with_one_flaw_does_not(Flaw flaw) =>
        await Assert
            .That(() => LoopContract.Verify(() => new Harness(flaw)))
            .Throws<LoopContractException>();

    sealed class Harness(Flaw flaw) : LoopHarness
    {
        readonly FlawedLoop _loop = new(flaw);

        public override ILoop Loop => _loop;

        public override void Pump() => _loop.Pump();

        public override void Stop() => _loop.Stop();

        public override void Advance(TimeSpan by) => _loop.Now += by;

        public override bool TrySetDrainBudget(TimeSpan budget)
        {
            _loop.Budget = budget;
            return true;
        }
    }

    sealed class FlawedLoop : ILoop
    {
        readonly Lock _gate = new();
        readonly Lock _driving = new();
        readonly LinkedList<Action> _ready = [];
        readonly List<(TimeSpan DueAt, ILoopTimer Timer)> _timers = [];
        readonly Flaw _flaw;
        int _owner;
        int _stopping;
        bool _isFenced;

        public FlawedLoop(Flaw flaw)
        {
            _flaw = flaw;
            Context = new LoopSynchronizationContext(this);
        }

        public TimeSpan Now { get; set; }

        public TimeSpan Budget { get; set; } = TimeSpan.FromSeconds(10);

        public string Name => "Flawed";

        public bool IsOnLoop =>
            _flaw == Flaw.SaysEveryThreadIsOnIt
            || Volatile.Read(ref _owner) == Environment.CurrentManagedThreadId;

        public LoopSynchronizationContext Context { get; }

        public void Post(Action<object?> continuation, object? state, in AwaitLabel label)
        {
            lock (_gate)
                if (!_isFenced)
                {
                    if (_flaw == Flaw.RunsTheNewestFirst)
                        _ready.AddFirst(() => continuation(state));
                    else
                        _ready.AddLast(() => continuation(state));
                    return;
                }

            ThreadPool.QueueUserWorkItem(_ => continuation(state));
        }

        public void PostAfter(TimeSpan delay, ILoopTimer timer, in AwaitLabel label)
        {
            lock (_gate)
                if (!_isFenced)
                {
                    _timers.Add((Now + delay, timer));
                    return;
                }

            timer.Cancel();
        }

        public void Pump() =>
            OnLoop(() =>
            {
                var due = TakeTimers(Now);
                using (InContext(_flaw != Flaw.FiresTimersOutsideItsContext))
                    RunAll(
                        due.Select(static timer => (Action)timer.Fire),
                        _flaw == Flaw.StrandsTimersBehindAFireThatThrows
                    );

                Action[] batch;
                lock (_gate)
                {
                    batch = [.. _ready];
                    _ready.Clear();
                }

                using (InContext(true))
                    RunAll(batch, _flaw == Flaw.LosesWorkBehindAThrow);
            });

        public void Stop()
        {
            if (Interlocked.Exchange(ref _stopping, 1) == 1)
                return;

            var began = Stopwatch.GetTimestamp();
            OnLoop(() =>
            {
                while (!_isFenced)
                {
                    Drain(() => !IsSpent());
                    var isSpent = IsSpent();
                    ILoopTimer[] timers;
                    lock (_gate)
                    {
                        timers = TakeTimers(TimeSpan.MaxValue);
                        _isFenced = timers.Length == 0 || isSpent;
                    }

                    if (isSpent && _flaw == Flaw.StrandsTimersPastItsBudget)
                        timers = [];
                    using (InContext(_flaw != Flaw.CancelsTimersOutsideItsContext))
                        RunAll(
                            timers.Select(static timer => (Action)timer.Cancel),
                            _flaw == Flaw.StrandsTimersBehindACancelThatThrows
                        );
                }

                if (!IsSpent() || _flaw != Flaw.DropsWorkPastItsBudget)
                    Drain(static () => true);
            });

            bool IsSpent() => Stopwatch.GetElapsedTime(began) >= Budget;
        }

        void Drain(Func<bool> mayGoOn)
        {
            using (InContext(true))
                while (mayGoOn() && Take() is { } one)
                    RunAll([one], false);
        }

        Action? Take()
        {
            lock (_gate)
            {
                var one = _ready.First?.Value;
                if (one is not null)
                    _ready.RemoveFirst();
                return one;
            }
        }

        ILoopTimer[] TakeTimers(TimeSpan until)
        {
            lock (_gate)
            {
                ILoopTimer[] taken =
                [
                    .. _timers.Where(one => one.DueAt <= until).Select(static one => one.Timer),
                ];
                _timers.RemoveAll(one => one.DueAt <= until);
                return taken;
            }
        }

        static void RunAll(IEnumerable<Action> work, bool stopsAtAThrow)
        {
            foreach (var one in work)
                try
                {
                    one();
                }
                catch (Exception e)
                {
                    AsyncFaults.Report(e, "flawed-loop", default);
                    if (stopsAtAThrow)
                        return;
                }
        }

        Installed InContext(bool isInstalled) =>
            new(isInstalled ? Context : new SynchronizationContext());

        void OnLoop(Action body)
        {
            if (_flaw == Flaw.DrainsBesideAPump)
                Own(body);
            else
                lock (_driving)
                    Own(body);
        }

        void Own(Action body)
        {
            var previous = Interlocked.Exchange(ref _owner, Environment.CurrentManagedThreadId);
            try
            {
                body();
            }
            finally
            {
                Volatile.Write(ref _owner, previous);
            }
        }

        readonly ref struct Installed
        {
            readonly SynchronizationContext? _previous;

            public Installed(SynchronizationContext context)
            {
                _previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(context);
            }

            public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
        }
    }
}
