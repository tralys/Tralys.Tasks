namespace Tralys.Tasks;

/// <summary>Waits for a task by blocking the thread. On a loop that deadlocks: what the task awaits resumes on the very thread that waits. So all but <see cref="JoinOwned"/> refuse to under a loop's context.</summary>
public static class Blocking
{
    /// <summary>Waits until <paramref name="task"/> is over, and throws what it threw.</summary>
    /// <exception cref="InvalidOperationException">The caller is on a loop.</exception>
    public static void Run(Task task)
    {
        GuardOffLoop();
        task.GetAwaiter().GetResult();
    }

    /// <summary>Waits until <paramref name="task"/> is over, and hands over its result or throws what it threw.</summary>
    /// <exception cref="InvalidOperationException">The caller is on a loop.</exception>
    public static T Run<T>(Task<T> task)
    {
        GuardOffLoop();
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Waits up to <paramref name="timeout"/> for <paramref name="task"/> to end, for a teardown.</summary>
    /// <returns>Whether it is over, however it ended: what it threw is not thrown here.</returns>
    /// <exception cref="InvalidOperationException">The caller is on a loop.</exception>
    public static bool Join(Task task, TimeSpan timeout)
    {
        GuardOffLoop();
        return Settled(task, timeout);
    }

    /// <summary>As <see cref="Join"/>, but allowed on a loop too: for work of the caller's own, nothing of which needs that loop to run.</summary>
    /// <returns>Whether it is over, however it ended: what it threw is not thrown here.</returns>
    public static bool JoinOwned(Task task, TimeSpan timeout) => Settled(task, timeout);

    // Not AsyncWaitHandle, which makes an OS event held until finalized.
    private static bool Settled(Task task, TimeSpan timeout)
    {
        try
        {
            return task.Wait(timeout);
        }
        catch (AggregateException)
        {
            return true;
        }
    }

    private static void GuardOffLoop()
    {
        if (SynchronizationContext.Current is LoopSynchronizationContext context)
            throw new InvalidOperationException(
                $"Blocking wait on loop '{context.Loop.Name}' would deadlock it against its own continuation."
            );
    }
}
