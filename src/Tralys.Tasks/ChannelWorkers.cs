using System.Threading.Channels;

namespace Tralys.Tasks;

/// <summary>A bounded queue drained by workers a pump host runs, for blocking work that must stay off the thread that
/// produces it. Any thread may write.</summary>
public sealed class ChannelWorkers<T>
{
    private readonly Channel<T> _channel;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Worker[] _workers;
    private readonly Action<T> _handle;
    private readonly Action? _drained;
    private readonly Lock _starting = new();
    private int _started;
    private bool _isHeard;

    /// <summary>Makes workers that handle nothing until <see cref="Start"/>; what is written before then waits.</summary>
    /// <param name="workerCount">How many items may be handled at once.</param>
    /// <param name="name">Names each worker by its number, from zero.</param>
    /// <param name="capacity">How many items may wait; <see cref="TryWrite"/> refuses the next.</param>
    /// <param name="handle">Runs on a worker for each item. What escapes it, a cancellation included, ends that worker
    /// and reaches the sink of <see cref="AsyncFaults"/>, unless the host hears it itself (<see cref="IPumpHost.HearsFaults"/>).</param>
    /// <param name="drained">Runs on a worker after each pass in which it handled something and found the queue empty,
    /// before it parks. Another worker may still have an item in hand.</param>
    public ChannelWorkers(
        int workerCount,
        Func<int, string> name,
        int capacity,
        Action<T> handle,
        Action? drained = null
    )
    {
        _handle = handle;
        _drained = drained;

        _channel = Channel.CreateBounded<T>(
            new BoundedChannelOptions(capacity)
            {
                SingleWriter = false,
                SingleReader = false,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false,
            }
        );

        _workers = new Worker[workerCount];
        for (var i = 0; i < workerCount; i++)
            _workers[i] = new Worker(this, name(i));
    }

    /// <summary>Items written but not yet taken by a worker.</summary>
    public int Count => _channel.Reader.Count;

    /// <summary>How many workers it was made with.</summary>
    public int WorkerCount => _workers.Length;

    /// <summary>Queues <paramref name="item"/>, and never blocks.</summary>
    /// <returns>False when the queue is full or no longer takes work.</returns>
    public bool TryWrite(T item) => _channel.Writer.TryWrite(item);

    /// <summary>Starts every worker on <paramref name="host"/>; after a <see cref="Cancel"/> or <see cref="Drain"/> they
    /// end at once.</summary>
    /// <exception cref="InvalidOperationException">They were started before.</exception>
    public void Start(IPumpHost host)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            throw new InvalidOperationException("The workers were already started.");

        _isHeard = host.HearsFaults;
        lock (_starting)
            foreach (var worker in _workers)
                worker.Run = host.Start(worker);
    }

    /// <summary>Stops taking work and wakes the workers at once, leaving each to finish only the item in hand. Any
    /// thread may call it, also before or during <see cref="Start"/>, and again.</summary>
    /// <param name="joinTimeout">How long to wait for each worker.</param>
    /// <param name="release">Is given, on this thread, every item that was still queued.</param>
    /// <returns>How many items those were.</returns>
    public int Cancel(TimeSpan joinTimeout, Action<T> release)
    {
        _channel.Writer.TryComplete();
        _shutdown.Cancel();

        Join(joinTimeout);
        return ReleaseResidue(release);
    }

    /// <summary>Stops taking work and lets the workers finish what is queued, cancelling them only once they outrun
    /// <paramref name="joinTimeout"/>. Under a host that polls or steps them this thread runs the passes that finish it,
    /// for no longer than that; what escapes one ends its worker and reaches the sink of <see cref="AsyncFaults"/>,
    /// whatever the host hears. Any thread may call it, also before or during <see cref="Start"/>, and again.</summary>
    /// <param name="joinTimeout">How long to wait for each worker, and once more after the cancellation.</param>
    /// <param name="release">Is given, on this thread, every item the workers left queued.</param>
    /// <returns>How many items those were.</returns>
    public int Drain(TimeSpan joinTimeout, Action<T> release)
    {
        _channel.Writer.TryComplete();

        // Join before cancelling: the drain is what saves the tail, the token only bounds a wedge.
        if (Join(joinTimeout))
            FinishHere(joinTimeout);

        _shutdown.Cancel();
        Join(joinTimeout);
        return ReleaseResidue(release);
    }

    // Joined and yet not over: its host polls or steps it, and may never again.
    private void FinishHere(TimeSpan timeout)
    {
        _shutdown.CancelAfter(timeout);
        foreach (var worker in _workers)
            if (worker.Run is not null)
                worker.PumpHere();

        Join(timeout);
    }

    private int ReleaseResidue(Action<T> release)
    {
        var released = 0;
        while (_channel.Reader.TryRead(out var item))
        {
            release(item);
            released++;
        }

        return released;
    }

    private bool Join(TimeSpan timeout)
    {
        // A start under way first, or what it has yet to start would not be waited for.
        if (!_starting.TryEnter(timeout))
            return false;

        _starting.Exit();
        var joined = true;
        foreach (var worker in _workers)
            joined &= worker.Run?.Join(timeout) ?? true;

        return joined;
    }

    private sealed class Worker(ChannelWorkers<T> owner, string name) : IParkingPump
    {
        private int _isPassing;
        private volatile bool _isOver;
        private volatile IPumpRun? _run;

        public string Name => name;

        public IPumpRun? Run
        {
            get => _run;
            set => _run = value;
        }

        public bool Stopped =>
            owner._shutdown.IsCancellationRequested || owner._channel.Reader.Completion.IsCompleted;

        public bool PumpOnce()
        {
            // A drain may ask for a pass while the host runs one, or from within one.
            if (_isOver || Interlocked.Exchange(ref _isPassing, 1) == 1)
                return false;

            try
            {
                return Pass();
            }
            finally
            {
                Volatile.Write(ref _isPassing, 0);
            }
        }

        private bool Pass()
        {
            var moved = false;
            while (!owner._shutdown.IsCancellationRequested)
            {
                if (!owner._channel.Reader.TryRead(out var item))
                {
                    if (moved)
                        owner._drained?.Invoke();
                    break;
                }

                owner._handle(item);
                moved = true;
            }

            return moved;
        }

        public void PumpHere()
        {
            try
            {
                PumpOnce();
            }
            catch (Exception fault)
            {
                _isOver = true;
                AsyncFaults.Deliver(fault, name, default);
            }
        }

        public bool Park()
        {
            var token = owner._shutdown.Token;
            try
            {
                return Blocking.Run(owner._channel.Reader.WaitToReadAsync(token).AsTask())
                    && !token.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        public void Exited(Exception? fault)
        {
            _isOver = true;

            // Not Report, which only counts a cancellation: one that ends a worker ends it for good.
            if (fault is not null && !owner._isHeard)
                AsyncFaults.Deliver(fault, name, default);
        }
    }
}
