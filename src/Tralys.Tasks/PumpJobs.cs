using System.Runtime.CompilerServices;

namespace Tralys.Tasks;

/// <summary>Work a pump host runs once, off its caller's thread: a threaded host on the thread pool, a stepped host in
/// its next step. What a stepped assembly would otherwise hand the pool.</summary>
public static class PumpJobs
{
    /// <summary>Runs <paramref name="work"/> once; what escapes it reaches <see cref="AsyncFaults"/>, unless
    /// <paramref name="host"/> hears it itself (<see cref="IPumpHost.HearsFaults"/>).</summary>
    /// <returns>The run that does it, to join.</returns>
    public static IPumpRun Post(this IPumpHost host, string name, Action work) =>
        host.Start(new Posted(name, work, host.HearsFaults));

    /// <summary>Starts <paramref name="work"/> once, as <see cref="Post(IPumpHost, string, Action)"/> would; what it
    /// throws after its first wait reaches <see cref="AsyncFaults"/> whatever the host.</summary>
    /// <returns>The run that starts it, which is over at its first wait.</returns>
    public static IPumpRun Post(this IPumpHost host, string name, Func<ValueTask> work) =>
        host.Post(
            name,
            () =>
            {
                var task = work();
                if (task.IsCompleted)
                    task.GetAwaiter().GetResult();
                else
                    task.Forget(name);
            }
        );

    /// <inheritdoc cref="Post(IPumpHost, string, Func{ValueTask})"/>
    [OverloadResolutionPriority(1)]
    public static IPumpRun Post(this IPumpHost host, string name, Func<Task> work) =>
        host.Post(name, () => new ValueTask(work()));

    /// <summary>Starts <paramref name="work"/> once, completing when its task does.</summary>
    [OverloadResolutionPriority(1)]
    public static Task Run(this IPumpHost host, string name, Func<Task> work) =>
        host.Run<Task>(name, work).Unwrap();

    /// <inheritdoc cref="Run(IPumpHost, string, Func{Task})"/>
    [OverloadResolutionPriority(1)]
    public static Task<T> Run<T>(this IPumpHost host, string name, Func<Task<T>> work) =>
        host.Run<Task<T>>(name, work).Unwrap();

    /// <inheritdoc cref="Run(IPumpHost, string, Func{Task})"/>
    public static Task Run(this IPumpHost host, string name, Func<ValueTask> work) =>
        host.Run(name, () => work().AsTask());

    /// <inheritdoc cref="Run(IPumpHost, string, Func{Task})"/>
    public static Task<T> Run<T>(this IPumpHost host, string name, Func<ValueTask<T>> work) =>
        host.Run(name, () => work().AsTask());

    /// <summary>Runs <paramref name="work"/> once, completing with what it returns or throws.</summary>
    public static Task<T> Run<T>(this IPumpHost host, string name, Func<T> work)
    {
        var job = new Job<T>(name, work);
        host.Start(job);
        return job.Completion;
    }

    /// <summary>Resumes the awaiting method on a pass <paramref name="host"/> runs, never on the thread it left.</summary>
    public static PumpHop SwitchTo(this IPumpHost host, string name) => new(host, name);

    static void RunAsCaller(ExecutionContext? caller, Action work)
    {
        if (caller is null)
            work();
        else
            ExecutionContext.Run(caller, static state => CallbackState.As<Action>(state)(), work);
    }

    sealed class Posted(string name, Action work, bool isHeard) : IAwaitingPump
    {
        readonly ExecutionContext? _caller = ExecutionContext.Capture();
        int _ran;

        public string Name => name;

        public bool Stopped => Volatile.Read(ref _ran) != 0;

        public bool PumpOnce()
        {
            if (Interlocked.Exchange(ref _ran, 1) != 0)
                return false;

            RunAsCaller(_caller, work);
            return true;
        }

        public ValueTask<bool> WaitAsync() => new(!Stopped);

        public void Exited(Exception? fault)
        {
            if (fault is not null && !isHeard)
                AsyncFaults.Report(fault, name, default);
        }
    }

    sealed class Job<T>(string name, Func<T> work) : IAwaitingPump
    {
        readonly TaskCompletionSource<T> _completion = new();
        readonly ExecutionContext? _caller = ExecutionContext.Capture();
        int _ran;

        public string Name => name;

        public Task<T> Completion => _completion.Task;

        public bool Stopped => Volatile.Read(ref _ran) != 0;

        public bool PumpOnce()
        {
            if (Interlocked.Exchange(ref _ran, 1) != 0)
                return false;

            RunAsCaller(_caller, Complete);
            return true;
        }

        void Complete()
        {
            try
            {
                _completion.SetResult(work());
            }
            catch (Exception e)
            {
                _completion.SetException(e);
            }
        }

        public ValueTask<bool> WaitAsync() => new(!Stopped);

        public void Exited(Exception? fault)
        {
            if (fault is not null)
                _completion.TrySetException(fault);
        }
    }
}

/// <summary>What <see cref="PumpJobs.SwitchTo"/> hands to <c>await</c>.</summary>
public readonly struct PumpHop
{
    private readonly IPumpHost _host;
    private readonly string _name;

    internal PumpHop(IPumpHost host, string name) => (_host, _name) = (host, name);

    /// <summary>Called by <c>await</c>.</summary>
    public Awaiter GetAwaiter() => new(_host, _name);

    /// <summary>Called by <c>await</c>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion
    {
        private readonly IPumpHost _host;
        private readonly string _name;

        internal Awaiter(IPumpHost host, string name) => (_host, _name) = (host, name);

        /// <summary>Always false: a completed awaitable resumes inline, on the very thread being left.</summary>
        public bool IsCompleted => false;

        /// <summary>Nothing to hand over; the hop has landed.</summary>
        public void GetResult() { }

        /// <inheritdoc/>
        public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) => _host.Post(_name, continuation);
    }
}
