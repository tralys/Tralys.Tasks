namespace Tralys.Tasks;

/// <summary>The lifetime an awaited hop must survive, plus a single-flight table so one operation never runs twice over its own await.</summary>
public abstract class LoopScope : IAlive
{
    private Dictionary<string, long>? _inFlight;
    private long _flights;

    /// <summary>Starts out alive.</summary>
    protected LoopScope()
        : this(alive: true) { }

    /// <summary>Starts out as <paramref name="alive"/> says: a scope made dead refuses every flight.</summary>
    protected LoopScope(bool alive) => IsAlive = alive;

    /// <inheritdoc/>
    public bool IsAlive { get; private set; }

    /// <summary>Ends the scope for good: an await guarded by it throws <see cref="AbandonedException"/> at its resume.</summary>
    public void End() => IsAlive = false;

    /// <summary>Refuses a second concurrent run of <paramref name="op"/>: two callers can both pass a synchronous gate before either await returns. A scope that has ended refuses every run.</summary>
    /// <returns>The flight, to dispose once the operation is over; check <see cref="SingleFlight.IsAcquired"/> first.</returns>
    public SingleFlight Once(string op) =>
        IsAlive && (_inFlight ??= []).TryAdd(op, _flights + 1)
            ? new(this, op, ++_flights)
            : default;

    // Only the flight that holds it: one disposed twice must not free whoever took the operation in between.
    private void Release(string op, long flight)
    {
        if (_inFlight?.GetValueOrDefault(op) == flight)
            _inFlight.Remove(op);
    }

    /// <summary>One run of an operation, or the refusal of one.</summary>
    public readonly struct SingleFlight : IDisposable
    {
        private readonly LoopScope? _scope;
        private readonly string _op;
        private readonly long _flight;

        internal SingleFlight(LoopScope scope, string op, long flight) =>
            (_scope, _op, _flight) = (scope, op, flight);

        /// <summary>False when the operation was already running, or the scope had ended.</summary>
        public bool IsAcquired => _scope is not null;

        /// <summary>Lets the next run in. Does nothing on a refused flight, or the second time.</summary>
        public void Dispose() => _scope?.Release(_op, _flight);
    }
}
