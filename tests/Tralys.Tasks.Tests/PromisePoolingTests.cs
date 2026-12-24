using System.Threading.Tasks.Sources;

namespace Tralys.Tasks.Tests;

public class PromisePoolingTests
{
    private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Pooling");

    [Test]
    public async Task GetResult_on_a_pending_pooled_source_does_not_recycle_it()
    {
        var promise = PromiseSource<int>.Rent(Label);
        var task = promise.TakeTask();

        Assert.Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult());

        // Recycling a promise its producer still holds would settle whoever rents it next.
        await Assert.That(promise.TrySetResult(42)).IsTrue();
        await Assert.That(await task).IsEqualTo(42);
    }

    [Test]
    public async Task A_promise_hands_out_its_task_once()
    {
        var promise = PromiseSource<int>.Rent(Label);
        var task = promise.TakeTask();

        Assert.Throws<InvalidOperationException>(() => promise.TakeTask());

        await Assert.That(promise.TrySetResult(1)).IsTrue();
        await Assert.That(await task).IsEqualTo(1);
    }

    [Test]
    public async Task A_source_retires_before_its_token_comes_round_again()
    {
        var first = PromiseSource<int>.Rent(Label);
        var firstTask = first.TakeTask();
        await Assert.That(first.TrySetResult(0)).IsTrue();
        await firstTask;

        for (var i = 0; i < ushort.MaxValue; i++)
        {
            var promise = PromiseSource<int>.Rent(Label);
            var task = promise.TakeTask();
            await Assert.That(promise.TrySetResult(i)).IsTrue();
            await task;
        }

        var live = PromiseSource<int>.Rent(Label);
        var liveTask = live.TakeTask();

        first.TrySetResult(99);

        await Assert.That(liveTask.IsCompleted).IsFalse();
        await Assert.That(live.TrySetResult(1)).IsTrue();
        await Assert.That(await liveTask).IsEqualTo(1);
    }

    [Test]
    public async Task A_retired_source_refuses_its_first_handle_rather_than_reading_as_pending()
    {
        // A type of its own, as only a source nobody rented before hands out the first token.
        var first = PromiseSource<Unshared>.Rent(Label);
        var firstTask = first.TakeTask();
        first.TrySetResult(default);
        await firstTask;

        for (var i = 0; i < ushort.MaxValue; i++)
        {
            var promise = PromiseSource<Unshared>.Rent(Label);
            var task = promise.TakeTask();
            promise.TrySetResult(default);
            await task;
        }

        Assert.Throws<InvalidOperationException>(() => _ = first.Status);
        Assert.Throws<InvalidOperationException>(() => first.TakeTask());
    }

    private readonly struct Unshared;

    [Test]
    public async Task A_recycled_source_rejects_its_stale_token()
    {
        var promise = PromiseSource<int>.Rent(Label);
        var task = promise.TakeTask();

        await Assert.That(promise.TrySetResult(7)).IsTrue();
        await Assert.That(await task).IsEqualTo(7);

        Assert.Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult());
        Assert.Throws<InvalidOperationException>(() => _ = promise.Status);
    }

    [Test]
    public async Task A_stale_producer_cannot_settle_the_next_rental()
    {
        var first = PromiseSource<int>.Rent(Label);
        await Assert.That(first.TrySetResult(1)).IsTrue();
        await Assert.That(await first.TakeTask()).IsEqualTo(1);

        var second = PromiseSource<int>.Rent(Label);

        await Assert
            .That(first.TrySetResult(99))
            .IsFalse()
            .Because("a consumed rental's handle must be inert");

        await Assert.That(second.TrySetResult(2)).IsTrue();
        await Assert.That(await second.TakeTask()).IsEqualTo(2);
    }

    [Test]
    public async Task A_preserved_task_survives_more_than_one_await()
    {
        var promise = PromiseSource<int>.Rent(Label);
        var preserved = promise.TakeTask().Preserve();

        await Assert.That(promise.TrySetResult(9)).IsTrue();

        await Assert.That(await preserved).IsEqualTo(9);
        await Assert.That(await preserved).IsEqualTo(9);

        await Assert
            .That(promise.TrySetResult(99))
            .IsFalse()
            .Because("Preserve consumes the rental exactly once");
    }

    [Test]
    public async Task A_promise_settles_exactly_once()
    {
        var promise = PromiseSource<int>.Rent(Label);

        await Assert.That(promise.TrySetResult(1)).IsTrue();
        await Assert.That(promise.TrySetResult(2)).IsFalse();
        await Assert.That(promise.TrySetException(new InvalidOperationException())).IsFalse();
        await Assert.That(promise.TrySetCanceled()).IsFalse();

        await Assert.That(await promise.TakeTask()).IsEqualTo(1);
    }

    [Test]
    public async Task Racing_producers_settle_exactly_one_winner()
    {
        const int Rounds = 100_000;
        var promises = new Promise<int>[Rounds];
        for (var round = 0; round < Rounds; round++)
            promises[round] = PromiseSource<int>.Rent(Label);

        var won = new int[Rounds];
        var arrived = 0;
        Thread[] producers = [new(() => Produce(1)), new(() => Produce(2))];
        foreach (var producer in producers)
            producer.Start();
        foreach (var producer in producers)
            producer.Join();

        var contested = 0;
        for (var round = 0; round < Rounds; round++)
        {
            var task = promises[round].TakeTask();
            if (!task.IsCompleted || await task != won[round])
                contested++;
        }

        await Assert.That(contested).IsEqualTo(0);

        void Produce(int value)
        {
            for (var round = 0; round < Rounds; round++)
            {
                Interlocked.Increment(ref arrived);
                var spin = new SpinWait();
                while (Volatile.Read(ref arrived) < 2 * (round + 1))
                    spin.SpinOnce(sleep1Threshold: -1);

                if (Claims(promises[round], value))
                    Interlocked.Add(ref won[round], value);
            }
        }

        // A second claim makes the settle itself throw, which would end the process from here.
        static bool Claims(Promise<int> promise, int value)
        {
            try
            {
                return promise.TrySetResult(value);
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    [Test]
    public async Task The_void_promise_reports_status_and_completes()
    {
        var promise = PromiseSource.Rent(Label);
        await Assert.That(promise.Label.Name).IsEqualTo("Test.Pooling");
        await Assert.That(promise.Status).IsEqualTo(ValueTaskSourceStatus.Pending);

        await Assert.That(promise.TrySetResult()).IsTrue();
        await Assert.That(promise.Status).IsEqualTo(ValueTaskSourceStatus.Succeeded);

        await promise.TakeTask();
    }

    [Test]
    public async Task A_spent_promise_still_names_the_label_it_was_rented_under()
    {
        var valued = PromiseSource<int>.Rent(Label);
        var empty = PromiseSource.Rent(Label);
        valued.TrySetResult(1);
        empty.TrySetResult();
        await valued.TakeTask();
        await empty.TakeTask();

        await Assert.That(valued.Label).IsEqualTo(Label);
        await Assert.That(empty.Label).IsEqualTo(Label);
    }

    [Test]
    public async Task A_faulted_promise_throws_its_fault_at_the_await()
    {
        var promise = PromiseSource<int>.Rent(Label);
        await Assert.That(promise.TrySetException(new InvalidOperationException("boom"))).IsTrue();

        await Assert
            .ThrowsAsync<InvalidOperationException>(async () => _ = await promise.TakeTask())
            .WithMessage("boom");
    }

    [Test]
    public async Task A_canceled_promise_surfaces_cancellation()
    {
        var promise = PromiseSource<int>.Rent(Label);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.That(promise.TrySetCanceled(cts.Token)).IsTrue();
        await Assert.That(promise.Status).IsEqualTo(ValueTaskSourceStatus.Canceled);

        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            _ = await promise.TakeTask()
        );
        await Assert.That(thrown?.CancellationToken).IsEqualTo(cts.Token);
    }
}
