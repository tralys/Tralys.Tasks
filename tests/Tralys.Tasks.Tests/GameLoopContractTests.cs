using Samples;
using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class GameLoopContractTests
{
    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public void The_sample_loop_honours_the_contract() =>
        LoopContract.Verify(static () => new Harness());

    sealed class Harness : LoopHarness
    {
        readonly GameLoop _loop = new();

        public override ILoop Loop => _loop;

        public override void Pump() => _loop.RunFrame(0);

        public override void Stop() => _loop.Stop();

        public override bool TrySetDrainBudget(TimeSpan budget) => false;

        public override void Advance(TimeSpan by) => _loop.RunFrame(by.TotalSeconds);
    }
}
