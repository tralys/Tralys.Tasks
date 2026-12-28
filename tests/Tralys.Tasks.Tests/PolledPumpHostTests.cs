using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class PolledPumpHostTests
{
    [Test]
    public async Task A_pump_that_has_stopped_gets_no_pass_after_the_one_that_stopped_it()
    {
        var pumps = new PolledPumpHost();
        var once = new CountingPump(stopsAfter: 1);
        var live = new CountingPump(stopsAfter: int.MaxValue);
        pumps.Add(once);
        pumps.Add(live);

        for (var i = 0; i < 3; i++)
            pumps.Poll();

        await Assert.That(once.Passes).IsEqualTo(1);
        await Assert.That(live.Passes).IsEqualTo(3);
    }

    [Test]
    public async Task A_pump_whose_pass_throws_is_told_and_let_go_and_the_others_go_on()
    {
        var heard = new List<Exception>();
        var pumps = new PolledPumpHost(heard.Add);
        var faulty = new Ending(() => throw new InvalidOperationException("broken"));
        var finished = new Ending(() => { });
        var live = new CountingPump(stopsAfter: int.MaxValue);
        pumps.Start(faulty);
        pumps.Start(finished);
        pumps.Add(live);

        pumps.Poll();
        pumps.Poll();

        await Assert.That(faulty.Ends.Single()).IsTypeOf<InvalidOperationException>();
        await Assert.That(finished.Ends.Single()).IsNull();
        await Assert.That(heard).HasSingleItem();
        await Assert.That(live.Passes).IsEqualTo(2);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_pump_whose_own_end_throws_is_told_once_and_the_others_go_on(bool isFaulted)
    {
        var heard = new List<Exception>();
        var pumps = new PolledPumpHost(heard.Add);
        var faulty = new Ending(
            () =>
            {
                if (isFaulted)
                    throw new InvalidOperationException("pass");
            },
            () => throw new InvalidOperationException("end")
        );
        var behind = new CountingPump(stopsAfter: 2);
        pumps.Start(faulty);
        pumps.Add(behind);

        await Assert
            .That(() => pumps.Poll())
            .Throws<InvalidOperationException>()
            .WithMessage("end");
        pumps.Poll();

        await Assert.That(faulty.Ends).HasSingleItem();
        await Assert
            .That(heard.Select(static fault => fault.Message))
            .IsEquivalentTo(isFaulted ? ["pass"] : Array.Empty<string>());
        await Assert.That(behind.Passes).IsEqualTo(2);
        await Assert.That(pumps.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Two_pumps_that_throw_in_one_poll_both_leave_it_and_one_that_ended_in_it_is_let_go()
    {
        var pumps = new PolledPumpHost();
        var finished = new Ending(() => { });
        pumps.Start(finished);
        pumps.Add(new Ending(() => throw new InvalidOperationException("first")));
        pumps.Add(new Ending(() => throw new InvalidOperationException("second")));

        var thrown = Assert.Throws<AggregateException>(() => pumps.Poll());
        Assert.Throws<AggregateException>(() => pumps.Poll());

        await Assert.That(thrown.InnerExceptions).Count().IsEqualTo(2);
        await Assert.That(finished.Ends).HasSingleItem();
    }

    [Test]
    public async Task Work_that_posts_itself_again_runs_once_a_poll_and_a_step_fails_on_it()
    {
        var pumps = new PolledPumpHost();
        var stepped = new SteppedPumpHost();
        var ran = 0;
        Again(pumps);
        Again(stepped);

        pumps.Poll();
        pumps.Poll();
        var polled = ran;

        await Assert.That(polled).IsEqualTo(2);
        await Assert
            .That(stepped.Step)
            .Throws<InvalidOperationException>()
            .WithMessageContaining("again");

        void Again(IPumpHost host) =>
            host.Post(
                "again",
                () =>
                {
                    ran++;
                    Again(host);
                }
            );
    }

    [Test]
    public async Task A_poll_that_only_starts_a_pump_says_that_one_waits_for_its_first_pass()
    {
        var pumps = new PolledPumpHost();
        pumps.Start(new Ending(() => pumps.Add(new CountingPump(stopsAfter: 1))));

        var whileItWaits = pumps.Poll();
        var afterItsPass = pumps.Poll();

        await Assert.That(whileItWaits).IsTrue();
        await Assert.That(afterItsPass).IsFalse();
    }

    [Test]
    public async Task Work_posted_from_other_threads_while_it_polls_all_runs()
    {
        const int Jobs = 50_000;
        var pumps = new PolledPumpHost();
        var ran = 0;
        var posting = Task.Run(() =>
            Parallel.For(0, Jobs, _ => pumps.Post("job", () => Interlocked.Increment(ref ran)))
        );
        while (!posting.IsCompleted || !pumps.IsEmpty)
            pumps.Poll();

        await Assert.That(ran).IsEqualTo(Jobs);
    }

    [Test]
    public async Task What_a_step_ends_a_pump_with_leaves_the_step()
    {
        var pumps = new SteppedPumpHost();
        var faulty = new Ending(() => throw new InvalidOperationException("broken"));
        pumps.Start(faulty);

        await Assert
            .That(pumps.Step)
            .Throws<InvalidOperationException>()
            .WithMessageContaining("broken");
        await Assert.That(faulty.Ends).HasSingleItem();
        pumps.Step();
    }

    [Test]
    public async Task A_fault_and_what_its_pump_throws_on_hearing_it_leave_the_same_step()
    {
        var pumps = new SteppedPumpHost();
        pumps.Start(
            new Ending(
                () => throw new InvalidOperationException("pass"),
                () => throw new InvalidOperationException("end")
            )
        );

        var thrown = Assert.Throws<AggregateException>(pumps.Step);

        await Assert.That(thrown.InnerExceptions).Count().IsEqualTo(2);
        pumps.Step();
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task Posted_work_that_throws_reaches_the_sink_only_where_its_host_hears_no_fault()
    {
        using var sink = FaultSink.Collecting();
        var stepped = new SteppedPumpHost();
        var polled = new PolledPumpHost();
        stepped.Post("stepped", () => throw new InvalidOperationException("broken"));
        polled.Post("polled", () => throw new InvalidOperationException("broken"));

        Assert.Throws<InvalidOperationException>(stepped.Step);
        polled.Poll();

        await Assert.That(sink.Faults.Single().Context).IsEqualTo("polled");
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task A_periodic_pass_that_throws_reaches_the_sink_only_where_its_host_hears_no_fault()
    {
        using var sink = FaultSink.Collecting();
        var stepped = new SteppedPumpHost();
        var polled = new PolledPumpHost();
        Broken("stepped").Start(stepped);
        Broken("polled").Start(polled);

        Assert.Throws<InvalidOperationException>(stepped.Step);
        polled.Poll();

        await Assert.That(sink.Faults.Single().Context).IsEqualTo("polled");

        static PeriodicPump Broken(string name) =>
            new(
                name,
                TimeSpan.Zero,
                TimeProvider.System,
                () => throw new InvalidOperationException("broken")
            );
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task A_periodic_pump_that_a_cancellation_ends_reaches_the_sink()
    {
        using var sink = FaultSink.Collecting();
        var pumps = new PolledPumpHost();
        new PeriodicPump(
            "cancelled",
            TimeSpan.Zero,
            TimeProvider.System,
            () => throw new OperationCanceledException()
        ).Start(pumps);

        pumps.Poll();

        await Assert.That(sink.Faults.Single().Context).IsEqualTo("cancelled");
    }

    [Test]
    public async Task A_stop_from_another_thread_says_ended_only_once_the_pass_under_way_is_over()
    {
        var pumps = new PolledPumpHost();
        using var isPassing = new ManualResetEventSlim();
        using var mayEnd = new ManualResetEventSlim();
        var pump = new PeriodicPump(
            "passing",
            TimeSpan.Zero,
            TimeProvider.System,
            () =>
            {
                isPassing.Set();
                mayEnd.Wait();
            }
        );
        pump.Start(pumps);
        var polling = new Thread(() => pumps.Poll());
        polling.Start();
        isPassing.Wait();

        var duringThePass = pump.Stop(TimeSpan.Zero);
        mayEnd.Set();
        var afterIt = pump.Stop(TimeSpan.FromSeconds(30));
        polling.Join();

        await Assert.That(duringThePass).IsFalse();
        await Assert.That(afterIt).IsTrue();
    }

    sealed class Ending(Action pass, Action? exited = null) : IParkingPump
    {
        public List<Exception?> Ends { get; } = [];

        public string Name => "ending";

        public bool Stopped { get; private set; }

        public bool PumpOnce()
        {
            pass();
            Stopped = true;
            return false;
        }

        public bool Park() => !Stopped;

        public void Exited(Exception? fault)
        {
            Ends.Add(fault);
            exited?.Invoke();
        }
    }

    sealed class CountingPump(int stopsAfter) : IPump
    {
        public int Passes { get; private set; }

        public string Name => "counting";

        public bool Stopped => Passes >= stopsAfter;

        public bool PumpOnce()
        {
            Passes++;
            return false;
        }
    }
}
