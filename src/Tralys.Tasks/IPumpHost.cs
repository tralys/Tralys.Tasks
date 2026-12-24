namespace Tralys.Tasks;

/// <summary>What runs the pumps. Production gives each one a loop of its own, on the <see cref="ThreadedPumpHost"/> a
/// composition root hands out; a stepped host runs every pass on the thread that steps it. A pass always comes before
/// the first park or wait, and whatever ends a pump, it is told once.</summary>
public interface IPumpHost
{
    /// <summary>Starts running <paramref name="pump"/>'s passes, until its <see cref="IParkingPump.Park"/> says it
    /// has stopped.</summary>
    IPumpRun Start(IParkingPump pump);

    /// <summary>Starts running <paramref name="pump"/>'s passes, until its <see cref="IAwaitingPump.WaitAsync"/>
    /// says it has stopped.</summary>
    IPumpRun Start(IAwaitingPump pump);

    /// <summary>Whether the host itself passes on what ends a pump, as a stepped one throws it from its step, so that
    /// <see cref="PumpJobs.Post(IPumpHost, string, Action)"/> and <see cref="PeriodicPump"/> leave it to the host.</summary>
    bool HearsFaults => false;
}

/// <summary>One pump's loop on its host.</summary>
public interface IPumpRun
{
    /// <summary>The managed id of the thread the loop is on: a thread of its own from the moment that thread runs
    /// until it ends, or a stepper's for the length of one pass. 0 when no thread is.</summary>
    int ThreadId { get; }

    /// <summary>Waits up to <paramref name="timeout"/> for a loop that runs by itself to end, on a thread of its own
    /// or by awaiting between passes, or for a pass that a poll or a step has under way.</summary>
    /// <returns>Whether it has ended: false at once from within a pass of such a loop, or as its pump is told of its
    /// end, since it cannot end while it waits. Where a poll or a step runs the passes, whether none is running on
    /// another thread, so true at once between them and from within one.</returns>
    bool Join(TimeSpan timeout);
}
