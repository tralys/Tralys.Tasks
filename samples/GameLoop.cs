using Tralys.Tasks;

namespace Samples;

/// <summary>A loop that a game runs once a frame, on whichever thread draws it.</summary>
public sealed class GameLoop : ILoop
{
    private static readonly Action<object?> Fire = static timer =>
        CallbackState.As<ILoopTimer>(timer).Fire();

    private static readonly Action<object?> Cancel = static timer =>
        CallbackState.As<ILoopTimer>(timer).Cancel();

    // Held to touch the queues, and never while a continuation runs.
    private readonly Lock _gate = new();

    // Held for a whole frame or stop, so that no two threads run the loop at once.
    private readonly Lock _turn = new();

    private readonly Queue<(Action<object?> Run, object? State)> _posts = new();
    private readonly PriorityQueue<ILoopTimer, double> _timers = new();
    private double _now;
    private int _thread;
    private bool _stopped;

    public GameLoop() => Context = new LoopSynchronizationContext(this);

    public string Name => "Game";

    public LoopSynchronizationContext Context { get; }

    public bool IsOnLoop => Environment.CurrentManagedThreadId == Volatile.Read(ref _thread);

    public void Post(Action<object?> continuation, object? state, in AwaitLabel label)
    {
        lock (_gate)
        {
            if (!_stopped)
            {
                _posts.Enqueue((continuation, state));
                return;
            }
        }

        ThreadPool.QueueUserWorkItem(_ => continuation(state));
    }

    public void PostAfter(TimeSpan delay, ILoopTimer timer, in AwaitLabel label)
    {
        lock (_gate)
        {
            if (!_stopped)
            {
                _timers.Enqueue(timer, _now + delay.TotalSeconds);
                return;
            }
        }

        timer.Cancel();
    }

    /// <summary>Fires the timers that <paramref name="elapsed"/> seconds make due, then runs what was posted before the
    /// frame began. What that posts waits for the next frame, or an endless chain would freeze this one.</summary>
    public void RunFrame(double elapsed)
    {
        lock (_turn)
        {
            if (_stopped)
                return;

            using var onLoop = new Turn(this);
            _now += elapsed;
            var left = Queued;
            while (TryTakeTimer(_now, out var timer))
                Run(Fire, timer);
            for (; left > 0 && TryTakePost(out var post); left--)
                Run(post.Run, post.State);
        }
    }

    /// <summary>Runs what is queued and all it leads to, cancels every timer, and closes the loop.</summary>
    public void Stop()
    {
        lock (_turn)
        {
            if (_stopped)
                return;

            using var onLoop = new Turn(this);
            while (!TryClose())
            {
                if (TryTakePost(out var post))
                    Run(post.Run, post.State);
                else if (TryTakeTimer(double.MaxValue, out var timer))
                    Run(Cancel, timer);
            }
        }
    }

    private int Queued
    {
        get
        {
            lock (_gate)
                return _posts.Count;
        }
    }

    // One at a time: a continuation may stop the loop, which then has to find the rest.
    private bool TryTakePost(out (Action<object?> Run, object? State) post)
    {
        lock (_gate)
            return _posts.TryDequeue(out post);
    }

    private bool TryTakeTimer(double until, out ILoopTimer? timer)
    {
        lock (_gate)
        {
            if (_timers.TryPeek(out timer, out var dueAt) && dueAt <= until)
                return _timers.TryDequeue(out timer, out _);

            timer = null;
            return false;
        }
    }

    // In one step with finding nothing left, or a post in between would never run.
    private bool TryClose()
    {
        lock (_gate)
            return _stopped = _posts.Count == 0 && _timers.Count == 0;
    }

    private void Run(Action<object?> run, object? state)
    {
        try
        {
            run(state);
        }
        catch (Exception e)
        {
            AsyncFaults.Report(e, Name, default);
        }
    }

    /// <summary>Makes the calling thread the loop's, under the loop's context, until disposed.</summary>
    private readonly ref struct Turn
    {
        private readonly GameLoop _loop;
        private readonly int _outer;
        private readonly SynchronizationContext? _previous;

        public Turn(GameLoop loop)
        {
            _loop = loop;
            _outer = loop._thread;
            _previous = SynchronizationContext.Current;
            Volatile.Write(ref loop._thread, Environment.CurrentManagedThreadId);
            SynchronizationContext.SetSynchronizationContext(loop.Context);
        }

        public void Dispose()
        {
            SynchronizationContext.SetSynchronizationContext(_previous);
            Volatile.Write(ref _loop._thread, _outer);
        }
    }
}
