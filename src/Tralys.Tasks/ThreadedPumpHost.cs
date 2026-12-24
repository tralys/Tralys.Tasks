namespace Tralys.Tasks;

/// <summary>The production host: every pump gets a loop of its own for its whole life, a named background thread for one
/// that parks and a loop on the thread pool for one that awaits. What a pump throws as it is told of its end reaches
/// <see cref="AsyncFaults"/>. Build one in the composition root alone: whatever is handed an <see cref="IPumpHost"/> instead
/// can be stepped. A loop keeps none of the <see cref="AsyncLocal{T}"/> values of whoever started it.</summary>
public sealed class ThreadedPumpHost : IPumpHost
{
    /// <inheritdoc/>
    public IPumpRun Start(IParkingPump pump)
    {
        var run = new ThreadRun(pump);
        run.Start();
        return run;
    }

    /// <inheritdoc/>
    public IPumpRun Start(IAwaitingPump pump) => new PoolRun(pump);

    static void Tell(Action<Exception?> exited, Exception? fault, string name)
    {
        try
        {
            exited(fault);
        }
        catch (Exception e)
        {
            AsyncFaults.Report(e, name, default);
        }
    }

    sealed class ThreadRun : IPumpRun
    {
        readonly IParkingPump _pump;
        readonly Thread _thread;
        int _threadId;

        public ThreadRun(IParkingPump pump)
        {
            _pump = pump;
            _thread = new Thread(Loop) { IsBackground = true, Name = pump.Name };
        }

        public int ThreadId => Volatile.Read(ref _threadId);

        public void Start() => _thread.UnsafeStart();

        public bool Join(TimeSpan timeout) =>
            Thread.CurrentThread != _thread && _thread.Join(timeout);

        void Loop()
        {
            Volatile.Write(ref _threadId, Environment.CurrentManagedThreadId);
            Exception? fault = null;
            try
            {
                do
                {
                    _pump.PumpOnce();
                } while (_pump.Park());
            }
            catch (Exception e)
            {
                fault = e;
            }

            // A live id would make the loop look current to whichever thread the runtime hands it next.
            Volatile.Write(ref _threadId, 0);
            Tell(_pump.Exited, fault, _pump.Name);
        }
    }

    sealed class PoolRun : IPumpRun
    {
        readonly IAwaitingPump _pump;
        readonly Task _loop;
        int _threadId;
        int _insideId;

        public PoolRun(IAwaitingPump pump)
        {
            _pump = pump;
            if (ExecutionContext.IsFlowSuppressed())
            {
                _loop = Task.Run(LoopAsync);
                return;
            }

            using (ExecutionContext.SuppressFlow())
                _loop = Task.Run(LoopAsync);
        }

        public int ThreadId => Volatile.Read(ref _threadId);

        public bool Join(TimeSpan timeout) =>
            Volatile.Read(ref _insideId) != Environment.CurrentManagedThreadId
            && Task.WaitAny([_loop], timeout) == 0;

        async Task LoopAsync()
        {
            Exception? fault = null;
            try
            {
                while (await Turn().OnAnyThread()) { }
            }
            catch (Exception e)
            {
                fault = e;
            }

            Volatile.Write(ref _insideId, Environment.CurrentManagedThreadId);
            Tell(_pump.Exited, fault, _pump.Name);
            Volatile.Write(ref _insideId, 0);
        }

        ValueTask<bool> Turn()
        {
            Volatile.Write(ref _insideId, Environment.CurrentManagedThreadId);
            try
            {
                Pass();
                return _pump.WaitAsync();
            }
            finally
            {
                Volatile.Write(ref _insideId, 0);
            }
        }

        void Pass()
        {
            Volatile.Write(ref _threadId, Environment.CurrentManagedThreadId);
            try
            {
                _pump.PumpOnce();
            }
            finally
            {
                Volatile.Write(ref _threadId, 0);
            }
        }
    }
}
