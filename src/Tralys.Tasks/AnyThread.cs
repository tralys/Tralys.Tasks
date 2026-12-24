using System.Runtime.CompilerServices;

namespace Tralys.Tasks;

/// <summary>The way off a loop.</summary>
public static class AnyThread
{
    /// <summary>Runs the continuation wherever the promise completed; the way off the loop by name, where a bare <c>ConfigureAwait(false)</c> would not say so.</summary>
    public static ConfiguredValueTaskAwaitable OnAnyThread(this ValueTask task) =>
        task.ConfigureAwait(false);

    /// <inheritdoc cref="OnAnyThread(ValueTask)"/>
    public static ConfiguredValueTaskAwaitable<T> OnAnyThread<T>(this ValueTask<T> task) =>
        task.ConfigureAwait(false);

    /// <inheritdoc cref="OnAnyThread(ValueTask)"/>
    public static ConfiguredTaskAwaitable OnAnyThread(this Task task) => task.ConfigureAwait(false);

    /// <inheritdoc cref="OnAnyThread(ValueTask)"/>
    public static ConfiguredTaskAwaitable<T> OnAnyThread<T>(this Task<T> task) =>
        task.ConfigureAwait(false);
}
