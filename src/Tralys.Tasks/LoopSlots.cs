namespace Tralys.Tasks;

/// <summary>So many at once and no more: whoever gives a slot back for a while takes one again in turn. Loop-only.</summary>
/// <param name="limit">How many slots there are.</param>
/// <param name="label">What a wait for one shows as.</param>
public class LoopSlots(int limit, AwaitLabel label)
{
    private readonly Queue<(Slot Slot, Promise Turn)> _returning = new();
    private int _inFlight;
    private bool _passingOn;

    private bool HasFree => _inFlight < limit;

    private bool Admits => HasFree && _returning.Count == 0;

    /// <summary>A slot while one is free and nobody waits for one again; null refuses whoever asks.</summary>
    public Slot? TryEnter() => Admits ? Hold() : null;

    /// <summary>A slot for somebody who must not be refused, which still counts against those after it.</summary>
    public Slot Hold()
    {
        var slot = new Slot(this);
        Take(slot);
        return slot;
    }

    /// <summary>A slot not held yet, for <see cref="Slot.TakeAgainAsync"/> to take.</summary>
    public Slot Outside() => new(this);

    private void Take(Slot slot)
    {
        _inFlight++;
        slot.IsHeld = true;
        slot.IsWaiting = false;
    }

    private void GiveBack(Slot slot)
    {
        if (!slot.IsHeld)
            return;

        slot.IsHeld = false;
        _inFlight--;
        PassOn();
    }

    private ValueTask TakeAgainAsync(Slot slot)
    {
        if (slot.IsHeld)
            return default;

        if (slot.IsWaiting)
            throw new InvalidOperationException("The slot already waits for its turn.");

        if (Admits)
        {
            Take(slot);
            return default;
        }

        var turn = PromiseSource.Rent(label);
        _returning.Enqueue((slot, turn));
        slot.IsWaiting = true;
        return turn.TakeTask();
    }

    // Whoever waits resumes inside this and may give the slot straight back: nested, a long line would overflow the stack.
    private void PassOn()
    {
        if (_passingOn)
            return;

        _passingOn = true;
        try
        {
            while (HasFree && _returning.TryDequeue(out var next))
            {
                Take(next.Slot);
                next.Turn.TrySetResult();
            }
        }
        finally
        {
            _passingOn = false;
        }
    }

    /// <summary>One place among those running. Disposing gives it back if it is held.</summary>
    public sealed class Slot : IDisposable
    {
        private readonly LoopSlots _slots;

        internal Slot(LoopSlots slots) => _slots = slots;

        internal bool IsHeld { get; set; }

        internal bool IsWaiting { get; set; }

        /// <summary>Gives the slot back ahead of a wait that reads nothing, for <see cref="TakeAgainAsync"/> to take
        /// again after it.</summary>
        public void GiveBack() => _slots.GiveBack(this);

        /// <summary>Waits for a free slot behind those that asked before it and ahead of every newcomer. One that
        /// has no more use for it meanwhile is handed its slot too, and passes it on by disposing it.</summary>
        /// <exception cref="InvalidOperationException">It waits already.</exception>
        public ValueTask TakeAgainAsync() => _slots.TakeAgainAsync(this);

        /// <summary>Gives the slot back if it is held.</summary>
        public void Dispose() => GiveBack();
    }
}
