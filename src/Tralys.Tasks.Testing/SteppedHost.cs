using System.Runtime.CompilerServices;

namespace Tralys.Tasks.Testing;

/// <summary>A clock and every loop it times, moving only when stepped: each <see cref="Step"/> is one frame, in which
/// the clock moves, what runs once a frame runs, and then every pump runs until nothing is left to move. A wait is
/// counted in that time, so a hang costs frames, never real time.</summary>
public sealed class SteppedHost
{
    readonly List<Action<TimeSpan>> _frame = [];
    long _framedAt;

    /// <summary>Makes a host with no loops.</summary>
    /// <param name="frameLength">How far each step moves the clock.</param>
    /// <param name="clock">The clock it moves; one of its own unless given.</param>
    public SteppedHost(TimeSpan frameLength, SteppedClock? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(frameLength, TimeSpan.Zero);
        FrameLength = frameLength;
        Clock = clock ?? new SteppedClock();
        _framedAt = Clock.GetTimestamp();
    }

    /// <summary>One simulated frame.</summary>
    public TimeSpan FrameLength { get; }

    /// <summary>What times every loop.</summary>
    public SteppedClock Clock { get; }

    /// <summary>Every loop started on the host; nothing runs between its steps.</summary>
    public SteppedPumpHost Pumps { get; } = new();

    /// <summary>How much simulated time a wait may take before it fails as a hang.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>What each whole step is measured with, such as the bytes it allocates; <see cref="Measured"/> totals
    /// it.</summary>
    public Func<Action, long>? Measure { get; init; }

    /// <summary>The steps taken so far.</summary>
    public long Frames { get; private set; }

    /// <summary>What <see cref="Measure"/> read across every step so far.</summary>
    public long Measured { get; private set; }

    /// <summary>Runs <paramref name="work"/> in every later step, after the clock moves and before the pumps run, with the
    /// time since the step before: what moves once a frame rather than as a pump, such as a client's frame.</summary>
    public void EachFrame(Action<TimeSpan> work) => _frame.Add(work);

    /// <summary>Puts the clock back on <paramref name="to"/>, for a world rewound to what it held then, and counts the
    /// next frame's length from there.</summary>
    public void Rewind(DateTimeOffset to)
    {
        Clock.Rewind(to);
        _framedAt = Clock.GetTimestamp();
    }

    /// <summary>One frame: the clock moves, what runs once a frame runs, then every pump runs until nothing is left to
    /// move.</summary>
    public void Step()
    {
        if (Measure is { } measure)
            Measured += measure(Frame);
        else
            Frame();
    }

    void Frame()
    {
        Clock.Advance(FrameLength);
        Frames++;
        var length = Clock.GetElapsedTime(_framedAt);
        _framedAt = Clock.GetTimestamp();
        // By index and as many as there were: the work may add more.
        var due = _frame.Count;
        for (var i = 0; i < due; i++)
            _frame[i](length);
        Pumps.Step();
    }

    /// <summary>Steps until <paramref name="condition"/> holds, failing once <paramref name="within"/> of simulated
    /// time, <see cref="Patience"/> unless named, passes without it.</summary>
    /// <exception cref="TimeoutException">The time passed and <paramref name="condition"/> still does not hold.</exception>
    public void Until(
        Func<bool> condition,
        [CallerArgumentExpression(nameof(condition))] string? what = null,
        TimeSpan? within = null
    )
    {
        var wait = within ?? Patience;
        if (!Within(condition, wait))
            throw new TimeoutException(
                $"Not reached within {wait.TotalSeconds}s of simulated time: {what}"
            );
    }

    /// <summary>Steps until <paramref name="condition"/> holds or <paramref name="within"/> of simulated time,
    /// <see cref="Patience"/> unless named, has passed.</summary>
    /// <returns>Whether it held.</returns>
    public bool Within(Func<bool> condition, TimeSpan? within = null)
    {
        var deadline = Clock.GetUtcNow() + (within ?? Patience);
        while (!condition())
        {
            if (Clock.GetUtcNow() >= deadline)
                return false;

            Step();
        }

        return true;
    }

    /// <summary>Steps until <paramref name="work"/> is done, and hands it back to await.</summary>
    public T Settle<T>(T work)
        where T : Task
    {
        Until(() => work.IsCompleted, "work queued on a loop");
        return work;
    }
}
