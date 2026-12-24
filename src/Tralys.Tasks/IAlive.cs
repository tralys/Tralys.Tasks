namespace Tralys.Tasks;

/// <summary>A subject whose continuations must not run once it is gone; <c>Guard.While</c> hoists that check into the await.</summary>
public interface IAlive
{
    /// <summary>False from the moment the subject is gone, and for good.</summary>
    bool IsAlive { get; }
}

/// <summary>The subject died mid-await. Cancellation rather than failure: benign at a fire-and-forget site, counted, never logged at error level.</summary>
public sealed class AbandonedException : OperationCanceledException
{
    /// <summary>Says the awaited subject has gone.</summary>
    public AbandonedException()
        : base("The awaited subject did not survive the hop.") { }

    /// <inheritdoc cref="Exception(string)"/>
    public AbandonedException(string message)
        : base(message) { }

    /// <inheritdoc cref="Exception(string, Exception)"/>
    public AbandonedException(string message, Exception innerException)
        : base(message, innerException) { }
}
