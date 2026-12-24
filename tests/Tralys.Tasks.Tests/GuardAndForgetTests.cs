using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

[NotInParallel(FaultSink.IsolationKey)]
public class GuardAndForgetTests
{
    private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Guard");

    private sealed class Subject : IAlive
    {
        public bool IsAlive { get; set; } = true;
    }

    [Test]
    public async Task A_live_guard_passes_the_value_through()
    {
        var subject = new Subject();
        var promise = PromiseSource<int>.Rent(Label);

        var task = Guarded();
        await Assert.That(promise.TrySetResult(5)).IsTrue();

        await Assert.That(await task).IsEqualTo(5);

        async Task<int> Guarded() => await promise.TakeTask().While(subject);
    }

    [Test]
    public async Task A_guard_checked_on_a_completed_task_still_abandons()
    {
        var subject = new Subject { IsAlive = false };
        var promise = PromiseSource<int>.Rent(Label);
        await Assert.That(promise.TrySetResult(1)).IsTrue();

        await Assert
            .That(await Caught.Of(promise.TakeTask().While(subject)))
            .IsTypeOf<AbandonedException>();
    }

    [Test]
    public async Task The_promise_fault_outranks_the_guard()
    {
        var subject = new Subject { IsAlive = false };
        var promise = PromiseSource<int>.Rent(Label);
        await Assert.That(promise.TrySetException(new InvalidOperationException("boom"))).IsTrue();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            _ = await promise.TakeTask().While(subject)
        );
    }

    [Test]
    public async Task A_forgotten_fault_reaches_the_sink_with_its_context_and_label()
    {
        using var sink = FaultSink.Collecting();
        var faults = sink.Faults;

        var promise = PromiseSource.Rent(Label);
        await Assert.That(promise.TrySetException(new InvalidOperationException("boom"))).IsTrue();
        promise.TakeTask().Forget("test-site", Label);

        await Assert.That(faults.Count).IsEqualTo(1);
        await Assert.That(faults[0].Context).IsEqualTo("test-site");
        await Assert.That(faults[0].Label).IsEqualTo(Label);
        await Assert.That(faults[0].Exception).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task A_fault_landing_after_the_forget_still_reaches_the_sink()
    {
        using var sink = FaultSink.Collecting();
        var faults = sink.Faults;

        var promise = PromiseSource.Rent(Label);
        promise.TakeTask().Forget("pending-site");

        await Assert.That(faults).IsEmpty();
        await Assert.That(promise.TrySetException(new InvalidOperationException("late"))).IsTrue();

        await Assert.That(faults.Count).IsEqualTo(1);
        await Assert.That(faults[0].Context).IsEqualTo("pending-site");
    }

    [Test]
    public async Task A_cancellation_is_counted_benign_rather_than_reported()
    {
        using var sink = FaultSink.Collecting();
        var faults = sink.Faults;

        var before = AsyncFaults.BenignFaultCount;
        var promise = PromiseSource.Rent(Label);
        promise.TakeTask().Forget("benign-site");
        await Assert.That(promise.TrySetCanceled()).IsTrue();

        await Assert
            .That(faults)
            .IsEmpty()
            .Because("a cancellation is the steady state during shutdown, not a fault");
        await Assert.That(AsyncFaults.BenignFaultCount).IsGreaterThan(before);
    }

    [Test]
    public async Task An_onFault_handler_receives_the_fault_at_the_call_site()
    {
        var handled = new List<Exception>();
        var promise = PromiseSource.Rent(Label);

        promise.TakeTask().Forget("handled-site", handled.Add);
        await Assert.That(promise.TrySetException(new InvalidOperationException("mine"))).IsTrue();

        await Assert.That(handled.Count).IsEqualTo(1);
        await Assert.That(handled[0].Message).IsEqualTo("mine");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_onFault_handler_runs_on_the_loop_it_was_given_on_and_nowhere_once_that_has_stopped(
        bool isStopped
    )
    {
        using var sink = FaultSink.Collecting();
        var loop = new FakeLoop();
        var promise = PromiseSource.Rent(Label);
        List<bool> handledOnLoop = [];
        using (loop.EnterLoop())
            promise.TakeTask().Forget("looped-site", _ => handledOnLoop.Add(loop.IsOnLoop));
        if (isStopped)
            loop.Stop();

        var settling = new Thread(() =>
            promise.TrySetException(new InvalidOperationException("late"))
        );
        settling.Start();
        settling.Join();
        loop.Pump();

        await Assert.That(handledOnLoop).IsEquivalentTo(isStopped ? [] : new[] { true });
        await Assert.That(sink.Faults.Count).IsEqualTo(isStopped ? 1 : 0);
    }

    [Test]
    public async Task What_an_onFault_handler_throws_reaches_the_sink_and_not_whoever_settled()
    {
        using var sink = FaultSink.Collecting();
        var promise = PromiseSource.Rent(Label);
        promise
            .TakeTask()
            .Forget("throwing-site", static _ => throw new InvalidOperationException("handler"));

        await Assert.That(promise.TrySetException(new InvalidOperationException("task"))).IsTrue();

        await Assert.That(sink.Faults.Single().Exception.Message).IsEqualTo("handler");
        await Assert.That(sink.Faults.Single().Context).IsEqualTo("throwing-site");
    }

    [Test]
    public async Task An_abandonment_bypasses_the_onFault_handler()
    {
        var handled = new List<Exception>();
        var before = AsyncFaults.BenignFaultCount;
        var promise = PromiseSource.Rent(Label);

        promise.TakeTask().Forget("abandoned-site", handled.Add);
        await Assert.That(promise.TrySetException(new AbandonedException())).IsTrue();

        await Assert
            .That(handled)
            .IsEmpty()
            .Because("the subject is gone; there is nothing for the handler to do");
        await Assert.That(AsyncFaults.BenignFaultCount).IsGreaterThan(before);
    }
}
