namespace Tralys.Tasks;

internal readonly struct CapturedContext
{
    // A SynchronizationContext, a TaskScheduler where none was current, or null for neither.
    private readonly object? _target;
    private readonly bool _wasOnLoop;

    private CapturedContext(object target)
    {
        _target = target;
        _wasOnLoop = target is LoopSynchronizationContext { IsEntered: true };
    }

    public static CapturedContext Current => CurrentTarget is { } target ? new(target) : default;

    private static object? CurrentTarget
    {
        get
        {
            if (
                SynchronizationContext.Current is { } current
                && current.GetType() != typeof(SynchronizationContext)
            )
                return current;

            var scheduler = TaskScheduler.Current;
            return scheduler == TaskScheduler.Default ? null : scheduler;
        }
    }

    public bool IsHere =>
        _target switch
        {
            null => true,
            LoopSynchronizationContext loop => loop.IsEntered,
            _ => CurrentTarget == _target,
        };

    // Past its stop, a loop's posts run on some other thread.
    public bool HasLanded => _target is not LoopSynchronizationContext loop || loop.Loop.IsOnLoop;

    // Only where the await began on the loop: what closes a program down awaits on after stopping it.
    public ILoop? Missed =>
        _wasOnLoop && !HasLanded ? (_target as LoopSynchronizationContext)?.Loop : null;

    public void Post(
        Action<object?> run,
        SendOrPostCallback runOnContext,
        object? state,
        in AwaitLabel label
    )
    {
        switch (_target)
        {
            case null:
                ThreadPool.UnsafeQueueUserWorkItem(run, state, preferLocal: true);
                break;
            case LoopSynchronizationContext loop:
                loop.Loop.Post(run, state, in label);
                break;
            case SynchronizationContext context:
                context.Post(runOnContext, state);
                break;
            case TaskScheduler scheduler:
                try
                {
                    Task.Factory.StartNew(
                        run,
                        state,
                        CancellationToken.None,
                        TaskCreationOptions.DenyChildAttach,
                        scheduler
                    );
                }
                catch (TaskSchedulerException)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(run, state, preferLocal: true);
                }

                break;
        }
    }
}

internal readonly ref struct ContextScope
{
    private readonly SynchronizationContext? _previous;
    private readonly bool _isEntered;

    public ContextScope(SynchronizationContext context)
    {
        _previous = SynchronizationContext.Current;
        _isEntered = _previous != context;
        if (_isEntered)
            SynchronizationContext.SetSynchronizationContext(context);
    }

    public void Dispose()
    {
        if (_isEntered)
            SynchronizationContext.SetSynchronizationContext(_previous);
    }
}
