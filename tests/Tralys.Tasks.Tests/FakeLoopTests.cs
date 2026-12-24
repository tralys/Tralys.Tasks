using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class FakeLoopTests
{
    static readonly AwaitLabel Label = AwaitLabel.Create("Test.FakeLoop");

    [Test]
    public async Task What_one_loop_settles_for_another_waits_for_the_other_ones_pump()
    {
        var (waiting, settling) = (new FakeLoop(), new FakeLoop());
        var promise = PromiseSource<int>.Rent(Label);
        var resumed = false;
        using (waiting.EnterLoop())
            Wait().Forget();
        settling.Post(_ => promise.TrySetResult(1), null, Label);

        settling.Pump();
        var isEarly = resumed;
        waiting.Pump();

        await Assert.That(isEarly).IsFalse();
        await Assert.That(resumed).IsTrue();

        async ValueTask Wait()
        {
            await promise.TakeTask();
            resumed = true;
        }
    }

    [Test]
    public async Task Whichever_thread_pumps_it_is_on_it()
    {
        var loop = new FakeLoop();
        var ran = false;
        loop.Defer(() => ran = true);

        var pumping = new Thread(() => loop.Pump());
        pumping.Start();
        pumping.Join();

        await Assert.That(ran).IsTrue();
    }

    [Test]
    public async Task Timers_go_off_in_the_order_they_are_due()
    {
        var loop = new FakeLoop();
        var fired = new List<int>();
        using (loop.EnterLoop())
            foreach (var seconds in new[] { 2, 1, 3 })
                Fire(seconds).Forget();

        loop.Advance(TimeSpan.FromSeconds(3));
        loop.Pump();

        await Assert
            .That(fired)
            .IsEquivalentTo([1, 2, 3], TUnit.Assertions.Enums.CollectionOrdering.Matching);

        async ValueTask Fire(int seconds)
        {
            await loop.Delay(TimeSpan.FromSeconds(seconds), Label);
            fired.Add(seconds);
        }
    }

    [Test]
    public async Task A_stop_from_a_continuation_runs_what_was_queued_behind_it_on_the_loop_first()
    {
        var loop = new FakeLoop();
        var deferred = false;
        var wasDone = false;
        loop.Post(
            _ =>
            {
                loop.Stop();
                wasDone = deferred;
            },
            null,
            Label
        );
        loop.Defer(() => deferred = true);

        loop.Pump();

        await Assert.That(wasDone).IsTrue();
    }

    [Test]
    public async Task A_stop_from_a_due_timer_settles_the_one_due_behind_it_first()
    {
        var loop = new FakeLoop();
        var isSettled = false;
        var wasSettled = false;
        using (loop.EnterLoop())
        {
            Stop().Forget();
            Wait().Forget();
        }

        loop.Advance(TimeSpan.FromSeconds(1));

        await Assert.That(wasSettled).IsTrue();

        async ValueTask Stop()
        {
            await loop.Delay(TimeSpan.FromSeconds(1), Label);
            loop.Stop();
            wasSettled = isSettled;
        }

        async ValueTask Wait()
        {
            try
            {
                await loop.Delay(TimeSpan.FromSeconds(1), Label);
            }
            finally
            {
                isSettled = true;
            }
        }
    }

    [Test]
    public async Task What_a_stopping_loop_is_posted_waits_its_turn()
    {
        var loop = new FakeLoop();
        var order = new List<string>();
        loop.Post(
            _ =>
            {
                loop.Post(_ => order.Add("follow-up"), null, Label);
                order.Add("poster");
            },
            null,
            Label
        );
        loop.Post(_ => order.Add("queued before"), null, Label);

        loop.Stop();

        await Assert
            .That(order)
            .IsEquivalentTo(
                ["poster", "queued before", "follow-up"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    [Test]
    public async Task A_callback_that_throws_keeps_neither_the_rest_of_the_pump_nor_a_stop_from_ending()
    {
        var loop = new FakeLoop();
        var ran = 0;
        Exception? cancelled = null;
        using (loop.EnterLoop())
            Wait().Forget();
        for (var i = 0; i < 2; i++)
        {
            loop.Post(_ => throw new InvalidOperationException("broken"), null, Label);
            loop.Post(_ => ran++, null, Label);
        }

        await Assert.That(loop.Stop).Throws<InvalidOperationException>();
        await Assert.That(ran).IsEqualTo(2);
        await Assert.That(cancelled).IsNotNull();

        async ValueTask Wait()
        {
            try
            {
                await loop.Delay(TimeSpan.FromHours(1), Label);
            }
            catch (Exception e)
            {
                cancelled = e;
            }
        }
    }
}
