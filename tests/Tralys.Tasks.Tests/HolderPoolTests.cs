using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

[NotInParallel(FaultSink.IsolationKey)]
public class HolderPoolTests
{
    [Test]
    public async Task A_promise_recycled_again_after_a_rent_in_between_goes_to_one_renter()
    {
        using var sink = FaultSink.Collecting();
        Call first;
        Call second;
        int core;

        // The pool keeps a slot for each core, so a round its thread changed core in shows nothing.
        do
        {
            core = Thread.GetCurrentProcessorId();
            var twice = new Call();
            new Call().GiveBack();
            twice.GiveBack();
            Call.Rent();
            twice.GiveBack();
            first = Call.Rent();
            second = Call.Rent();
        } while (core != Thread.GetCurrentProcessorId());

        await Assert.That(second).IsNotSameReferenceAs(first);
    }

    [Test]
    public async Task A_result_read_a_second_time_before_its_promise_is_back_in_the_pool_is_refused()
    {
        using var sink = FaultSink.Collecting();
        var call = Call.Rent();
        var task = call.Settled(7);
        Exception? refusal = null;
        call.Recycling = () =>
        {
            call.Recycling = null;
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (InvalidOperationException e)
            {
                refusal = e;
            }
        };

        var result = await task;

        await Assert.That(result).IsEqualTo(7);
        await Assert.That(refusal).IsNotNull();
        await Assert.That(sink.Faults).IsEmpty();
    }

    sealed class Call : PooledPromise<Call, int>
    {
        public Action? Recycling { get; set; }

        public static Call Rent() => RentHolder(AwaitLabel.Unlabeled);

        public ValueTask<int> Settled(int value)
        {
            TrySetResult(Token, value);
            return TakeTask(Token);
        }

        public void GiveBack() => Recycle();

        protected override void OnRecycle() => Recycling?.Invoke();
    }
}
