using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class FakeLoopContractTests
{
    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public void FakeLoop_honours_the_loop_contract() =>
        LoopContract.Verify(static () => new Harness());

    sealed class Harness : LoopHarness
    {
        readonly FakeLoop _loop = new();

        public override ILoop Loop => _loop;

        public override void Pump() => _loop.Pump();

        public override void Stop() => _loop.Stop();

        public override bool TrySetDrainBudget(TimeSpan budget) => false;

        public override void Advance(TimeSpan by) => _loop.Advance(by);
    }
}
