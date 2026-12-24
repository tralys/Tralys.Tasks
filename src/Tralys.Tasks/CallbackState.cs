using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Tralys.Tasks;

/// <summary>Reads back the state an <see cref="Action{T}"/> of <see cref="object"/> callback was posted with.</summary>
public static class CallbackState
{
    /// <summary>The state as the <typeparamref name="T"/> its poster passed; any other state is a wiring fault, and throws.</summary>
    public static T As<T>(object? state) => state is T value ? value : Mismatch<T>(state);

    [DoesNotReturn, StackTraceHidden]
    private static T Mismatch<T>(object? state) =>
        throw new ArgumentException(
            $"A callback reading {typeof(T).Name} was posted {state?.GetType().Name ?? "null"}.",
            nameof(state)
        );
}
