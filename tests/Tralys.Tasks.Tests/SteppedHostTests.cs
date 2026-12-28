using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class SteppedHostTests
{
    [Test]
    public async Task What_a_frame_adds_runs_from_the_next_step_on()
    {
        var host = new SteppedHost(TimeSpan.FromSeconds(1));
        var added = 0;
        var isAdded = false;
        host.EachFrame(_ =>
        {
            if (!isAdded)
                host.EachFrame(_ => added++);
            isAdded = true;
        });

        host.Step();
        var inTheSameStep = added;
        host.Step();

        await Assert.That(inTheSameStep).IsEqualTo(0);
        await Assert.That(added).IsEqualTo(1);
    }
}
