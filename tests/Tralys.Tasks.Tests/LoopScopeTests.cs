namespace Tralys.Tasks.Tests;

public class ScopeTests
{
    private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Scope");

    private sealed class Scope : LoopScope
    {
        public Scope() { }

        public Scope(bool alive)
            : base(alive) { }
    }

    [Test]
    public async Task A_scope_that_ends_mid_hop_abandons_the_await_and_skips_the_tail()
    {
        var scope = new Scope();
        var promise = PromiseSource<int>.Rent(Label);
        var reachedTail = false;

        var running = Run(promise.TakeTask());

        scope.End();
        await Assert.That(promise.TrySetResult(5)).IsTrue();

        await Assert.That(reachedTail).IsFalse();
        await Assert.That(await Caught.Of(running)).IsTypeOf<AbandonedException>();

        async ValueTask Run(ValueTask<int> inner)
        {
            await inner.While(scope);
            reachedTail = true;
        }
    }

    [Test]
    public async Task Once_refuses_a_second_concurrent_run_of_the_same_op()
    {
        var scope = new Scope();

        using (var first = scope.Once("Create"))
        {
            await Assert.That(first.IsAcquired).IsTrue();

            using var second = scope.Once("Create");
            await Assert.That(second.IsAcquired).IsFalse();

            await Assert.That(scope.Once("Delete").IsAcquired).IsTrue();
        }

        await Assert.That(scope.Once("Create").IsAcquired).IsTrue();
    }

    [Test]
    public async Task A_flight_disposed_twice_does_not_free_the_one_after_it()
    {
        var scope = new Scope();
        var first = scope.Once("Create");
        first.Dispose();
        using var second = scope.Once("Create");

        first.Dispose();

        await Assert.That(second.IsAcquired).IsTrue();
        await Assert.That(scope.Once("Create").IsAcquired).IsFalse();
    }

    [Test]
    public async Task Once_on_a_dead_scope_never_acquires()
    {
        using var flight = new Scope(alive: false).Once("Create");

        await Assert.That(flight.IsAcquired).IsFalse();
    }
}
