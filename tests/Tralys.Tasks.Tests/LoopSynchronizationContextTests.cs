using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class LoopSynchronizationContextTests
{
    [Test]
    public async Task Send_runs_inline_under_its_own_context_on_loop_and_throws_off_loop()
    {
        var loop = new FakeLoop();
        SynchronizationContext? seen = null;

        using (new FakeLoop().EnterLoop())
            loop.Context.Send(_ => seen = SynchronizationContext.Current, null);
        await Assert.That(seen).IsEqualTo(loop.Context);

        loop.PretendOffLoop = true;
        Assert.Throws<InvalidOperationException>(() => loop.Context.Send(_ => { }, null));
    }
}
