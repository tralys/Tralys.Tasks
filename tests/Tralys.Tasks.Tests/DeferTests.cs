using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class DeferTests
{
    [Test]
    public async Task Work_deferred_after_the_loop_stopped_is_dropped_rather_than_run_off_it()
    {
        var loop = new FakeLoop();
        loop.Stop();
        loop.PretendOffLoop = true;
        var ran = false;

        loop.Defer(() => ran = true);

        await Assert.That(ran).IsFalse();
    }
}
