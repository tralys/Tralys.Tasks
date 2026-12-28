using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class PeriodicPumpTests
{
    [Test]
    public async Task A_late_poll_puts_off_no_later_pass_and_makes_one_for_all_it_missed()
    {
        var clock = new Clock();
        var pumps = new PolledPumpHost();
        var passedAt = new List<int>();
        new PeriodicPump(
            "periodic",
            TimeSpan.FromSeconds(10),
            clock,
            () => passedAt.Add(clock.Seconds)
        ).Start(pumps);

        foreach (var seconds in new[] { 9, 15, 19, 20, 55, 59, 60 })
        {
            clock.Seconds = seconds;
            pumps.Poll();
        }

        await Assert
            .That(passedAt)
            .IsEquivalentTo([15, 20, 55, 60], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task An_interval_too_short_for_a_timer_keeps_passing_on_a_host_that_waits_it_out()
    {
        using var isOver = new ManualResetEventSlim();
        var passes = 0;
        var pump = new PeriodicPump(
            "short",
            TimeSpan.Zero,
            TimeProvider.System,
            () =>
            {
                if (++passes == 3)
                    isOver.Set();
            },
            _ => isOver.Set()
        );

        pump.Start(new ThreadedPumpHost());
        isOver.Wait(TimeSpan.FromSeconds(30));

        await Assert.That(pump.Stop(TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That(passes).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task A_host_that_waits_it_out_rounds_a_part_of_a_millisecond_up()
    {
        var time = new Timers();
        var pump = new PeriodicPump(
            "frame",
            TimeSpan.FromSeconds(1.0 / 60),
            time,
            static () => { }
        );

        pump.Start(new ThreadedPumpHost());
        var period = await time.Period.WaitAsync(TimeSpan.FromSeconds(30));
        pump.Stop(TimeSpan.FromSeconds(30));

        await Assert.That(period).IsEqualTo(TimeSpan.FromMilliseconds(17));
    }

    [Test]
    public async Task A_zero_interval_passes_once_a_step_and_not_until_the_step_gives_up()
    {
        var clock = new Clock();
        var pumps = new SteppedPumpHost();
        var passes = 0;
        new PeriodicPump("every", TimeSpan.Zero, clock, () => passes++).Start(pumps);

        for (var i = 1; i <= 3; i++)
        {
            clock.Seconds = i;
            pumps.Step();
        }

        await Assert.That(passes).IsEqualTo(3);
    }

    [Test]
    public async Task A_stop_from_a_pass_the_host_runs_before_its_start_returns_has_ended_nothing()
    {
        bool? hasEnded = null;
        PeriodicPump? pump = null;
        pump = new PeriodicPump(
            "eager",
            TimeSpan.Zero,
            TimeProvider.System,
            () => hasEnded = pump?.Stop(TimeSpan.Zero)
        );

        pump.Start(new EagerHost());

        await Assert.That(hasEnded).IsFalse();
        await Assert.That(pump.Stop(TimeSpan.Zero)).IsTrue();
    }

    sealed class EagerHost : IPumpHost
    {
        readonly PolledPumpHost _pumps = new();

        public IPumpRun Start(IParkingPump pump) => Polled(_pumps.Start(pump));

        public IPumpRun Start(IAwaitingPump pump) => Polled(_pumps.Start(pump));

        IPumpRun Polled(IPumpRun run)
        {
            _pumps.Poll();
            return run;
        }
    }

    sealed class Timers : TimeProvider
    {
        readonly TaskCompletionSource<TimeSpan> _period = new();

        public Task<TimeSpan> Period => _period.Task;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            _period.TrySetResult(period);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    sealed class Clock : TimeProvider
    {
        public int Seconds { get; set; }

        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => Seconds;
    }
}
