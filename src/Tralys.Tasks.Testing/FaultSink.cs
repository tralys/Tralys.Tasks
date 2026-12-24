namespace Tralys.Tasks.Testing;

/// <summary>Redirects the process-global unobserved-fault sink for the scope; a redirect left in place swallows every later test's faults.</summary>
public sealed class FaultSink : IDisposable
{
    /// <summary>The <c>NotInParallel</c> key every test that opens a sink shares: two open at once take each other's faults.</summary>
    public const string IsolationKey = "tralys.tasks.faults";

    private static int _open;

    private readonly Action<AsyncFault> _collect;
    private readonly Action<AsyncFault>? _previous;
    private int _disposed;

    private readonly List<AsyncFault> _faults = [];

    private FaultSink()
    {
        _collect = Collect;
        Faults = new LockedView(_faults);
        _previous = AsyncFaults.Install(_collect);
    }

    /// <summary>Live: a fault that lands after it is read still shows up in it, and a read is safe while one lands
    /// on another thread.</summary>
    public IReadOnlyList<AsyncFault> Faults { get; }

    /// <summary>Installs a sink that collects, until disposed.</summary>
    /// <exception cref="InvalidOperationException">Another one is open.</exception>
    public static FaultSink Collecting()
    {
        if (Interlocked.Increment(ref _open) > 1)
        {
            Interlocked.Decrement(ref _open);
            throw new InvalidOperationException(
                "Another test has a fault sink open; every test that opens one carries "
                    + "[NotInParallel(FaultSink.IsolationKey)]."
            );
        }

        return new FaultSink();
    }

    /// <summary>Puts back the sink it replaced.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        AsyncFaults.Restore(_collect, _previous);
        Interlocked.Decrement(ref _open);
    }

    private void Collect(AsyncFault fault)
    {
        lock (_faults)
            _faults.Add(fault);
    }

    private sealed class LockedView(List<AsyncFault> faults) : IReadOnlyList<AsyncFault>
    {
        public int Count
        {
            get
            {
                lock (faults)
                    return faults.Count;
            }
        }

        public AsyncFault this[int index]
        {
            get
            {
                lock (faults)
                    return faults[index];
            }
        }

        public IEnumerator<AsyncFault> GetEnumerator()
        {
            AsyncFault[] copy;
            lock (faults)
                copy = [.. faults];
            return ((IEnumerable<AsyncFault>)copy).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }
}
