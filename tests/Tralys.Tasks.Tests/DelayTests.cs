using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class DelayTests
{
    private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Delay");

    [Test]
    public async Task A_zero_delay_completes_without_arming_a_timer()
    {
        var loop = new FakeLoop();

        var task = loop.Delay(TimeSpan.Zero, Label);

        await Assert.That(task.IsCompletedSuccessfully).IsTrue();
        await Assert.That(loop.ArmedTimers).IsEqualTo(0);
        await task;
    }

    [Test]
    public async Task A_due_delay_fires()
    {
        var loop = new FakeLoop();

        var task = loop.Delay(TimeSpan.FromSeconds(1), Label);

        await Assert.That(task.IsCompleted).IsFalse();
        await Assert.That(loop.Advance(TimeSpan.FromSeconds(2))).IsEqualTo(1);

        await Assert.That(task.IsCompletedSuccessfully).IsTrue();
        await task;
    }

    [Test]
    public async Task Advances_add_up_to_a_delay_no_one_of_them_reaches()
    {
        var loop = new FakeLoop();

        var task = loop.Delay(TimeSpan.FromSeconds(1), Label);

        await Assert.That(loop.Advance(TimeSpan.FromMilliseconds(600))).IsEqualTo(0);
        await Assert.That(loop.Advance(TimeSpan.FromMilliseconds(600))).IsEqualTo(1);
        await task;
    }

    [Test]
    public async Task A_stop_cancels_an_armed_delay_instead_of_firing_it()
    {
        var loop = new FakeLoop();

        var task = loop.Delay(TimeSpan.FromHours(1), Label);
        await Assert.That(task.IsCompleted).IsFalse();

        loop.Stop();

        await Assert
            .That(task.IsCanceled)
            .IsTrue()
            .Because("a far-future delay cancels at shutdown, never fires early");
        await Assert.That(await Caught.Of(task)).IsTypeOf<AbandonedException>();
    }
}
