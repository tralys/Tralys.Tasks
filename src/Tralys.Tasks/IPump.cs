namespace Tralys.Tasks;

/// <summary>A background loop's body, run one pass at a time on whatever thread its <see cref="IPumpHost"/> lends
/// it. A pump never starts a thread: production gives it a loop of its own, and a test steps it.</summary>
public interface IPump
{
    /// <summary>Names the thread a host gives the pump, and the pump in a host's reports.</summary>
    string Name { get; }

    /// <summary>Runs one pass on the calling thread, never waiting for work to arrive.</summary>
    /// <returns>Whether the pass moved anything.</returns>
    bool PumpOnce();

    /// <summary>Whether the pump has stopped for good, so no later pass moves anything: a host that polls it, and
    /// never parks or awaits it, learns of its end only here, and then tells it.</summary>
    bool Stopped { get; }
}

/// <summary>A pump whose loop parks the thread it owns between passes.</summary>
public interface IParkingPump : IPump
{
    /// <summary>Parks until work may be waiting.</summary>
    /// <returns>False once the pump has stopped, which ends its thread.</returns>
    bool Park();

    /// <summary>Runs on the pump's own thread as it ends: <paramref name="fault"/> is what escaped a pass or a park,
    /// null when <see cref="Park"/> ended it.</summary>
    void Exited(Exception? fault);
}

/// <summary>A pump whose loop awaits between passes and holds no thread while it waits — the one shape a
/// single-threaded head can run.</summary>
public interface IAwaitingPump : IPump
{
    /// <summary>Completes once work may be waiting.</summary>
    /// <returns>False once the pump has stopped, which ends its loop.</returns>
    ValueTask<bool> WaitAsync();

    /// <summary>Runs as the loop ends: <paramref name="fault"/> is what escaped a pass or a wait, null when
    /// <see cref="WaitAsync"/> ended it.</summary>
    void Exited(Exception? fault);
}
