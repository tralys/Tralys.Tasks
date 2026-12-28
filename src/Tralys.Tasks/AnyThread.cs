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

    /// <summary>Runs the body of an <c>await foreach</c>, and what follows it, wherever each step completed.</summary>
    public static ConfiguredCancelableAsyncEnumerable<T> OnAnyThread<T>(
        this IAsyncEnumerable<T> source
    ) => source.ConfigureAwait(false);

    /// <summary>Runs what follows an <c>await using</c> wherever the disposal completed.</summary>
    public static ConfiguredAsyncDisposable OnAnyThread(this IAsyncDisposable source) =>
        source.ConfigureAwait(false);
}
