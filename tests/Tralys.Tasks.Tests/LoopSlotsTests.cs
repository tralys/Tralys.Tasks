namespace Tralys.Tasks.Tests;

public class LoopSlotsTests
{
    [Test]
    public async Task Those_coming_back_are_served_in_turn_and_never_past_the_limit()
    {
        var slots = new LoopSlots(limit: 1, default);
        var first = slots.Hold();
        var second = slots.Hold();
        first.GiveBack();
        second.GiveBack();
        var running = slots.Hold();
        var arrival = slots.Hold();
        var firstTurn = first.TakeAgainAsync().AsTask();
        var secondTurn = second.TakeAgainAsync().AsTask();

        running.Dispose();
        var pastTheLimit = firstTurn.IsCompleted;
        arrival.Dispose();
        var (firstWent, secondWent) = (firstTurn.IsCompleted, secondTurn.IsCompleted);
        first.Dispose();
        first.Dispose();

        await Assert.That(pastTheLimit).IsFalse().Because("the arrival still fills the one slot");
        await Assert.That(firstWent).IsTrue();
        await Assert.That(secondWent).IsFalse();
        await Assert.That(secondTurn.IsCompleted).IsTrue();
        await Assert.That(slots.TryEnter()).IsNull();
    }

    [Test]
    public async Task A_newcomer_gets_no_free_slot_while_another_waits_to_come_back()
    {
        var slots = new LoopSlots(limit: 1, default);
        var running = slots.Hold();
        var (first, second) = (slots.Outside(), slots.Outside());
        LoopSlots.Slot? newcomer = null;
        var firstLeft = LeaveAtOnce();
        var secondTurn = second.TakeAgainAsync().AsTask();

        running.Dispose();

        await Assert.That(firstLeft.IsCompleted).IsTrue();
        await Assert.That(newcomer).IsNull();
        await Assert.That(secondTurn.IsCompleted).IsTrue();

        async Task LeaveAtOnce()
        {
            await first.TakeAgainAsync();
            first.Dispose();
            newcomer = slots.TryEnter();
        }
    }
}
