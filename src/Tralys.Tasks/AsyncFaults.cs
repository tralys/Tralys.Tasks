using System.Diagnostics;
using System.Reflection;

namespace Tralys.Tasks;

/// <summary>A fault nobody awaited.</summary>
/// <param name="Exception">What was thrown.</param>
/// <param name="Context">Where: the call site a <c>Forget</c> named, or the pump that ended.</param>
/// <param name="Label">What the work was awaited under, or <see cref="AwaitLabel.Unlabeled"/>.</param>
public readonly record struct AsyncFault(Exception Exception, string Context, AwaitLabel Label);

/// <summary>Where the exception of work nobody awaits goes.</summary>
public static class AsyncFaults
{
    private static long _benignFaults;

    private static Action<AsyncFault>? _sink;

    // The application's own build: this library's is a release one wherever it comes as a package.
    private static readonly bool FailsFast =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<DebuggableAttribute>() is
        { IsJITOptimizerDisabled: true };

    /// <summary>Installs the sink, once at host boot, and returns the one it replaces; unset, a fault reaches stderr and ends a debug build of the application, so a swallowed exception is never silent in a test run.</summary>
    public static Action<AsyncFault>? Install(Action<AsyncFault>? sink) =>
        Interlocked.Exchange(ref _sink, sink);

    /// <summary>Puts <paramref name="previous"/> back only while <paramref name="installed"/> is still the sink, so one installed since is kept.</summary>
    public static void Restore(Action<AsyncFault> installed, Action<AsyncFault>? previous)
    {
        // By what they call: a method group makes another delegate each time it is named.
        for (var current = Volatile.Read(ref _sink); current == installed; )
        {
            var seen = Interlocked.CompareExchange(ref _sink, previous, current);
            if (ReferenceEquals(seen, current))
                return;

            current = seen;
        }
    }

    /// <summary>Guard deaths and cancellations — the steady state during shutdown.</summary>
    public static long BenignFaultCount => Interlocked.Read(ref _benignFaults);

    /// <summary>Whether <paramref name="error"/> is a cancellation, an <see cref="AbandonedException"/> included.</summary>
    public static bool IsBenign(Exception error) => error is OperationCanceledException;

    /// <summary>Counts a benign fault and says so, for a caller that reports the rest itself.</summary>
    public static bool CountIfBenign(Exception error)
    {
        if (!IsBenign(error))
            return false;

        CountBenign();
        return true;
    }

    internal static void CountBenign() => Interlocked.Increment(ref _benignFaults);

    /// <summary>Counts cancellations; every other fault reaches the installed sink, or stderr with none installed, which ends a debug build of the application.</summary>
    public static void Report(Exception error, string context, AwaitLabel label)
    {
        if (!CountIfBenign(error))
            Deliver(error, context, label);
    }

    internal static void Deliver(Exception error, string context, AwaitLabel label)
    {
        var fault = new AsyncFault(error, context, label.OrUnlabeled);
        var sink = Volatile.Read(ref _sink);

        if (sink is null)
        {
            Console.Error.WriteLine($"[Tralys.Tasks] unobserved fault in {context}: {error}");
            if (FailsFast)
                Environment.FailFast($"Unobserved async fault in {context}", error);
            return;
        }

        sink(fault);
    }
}
