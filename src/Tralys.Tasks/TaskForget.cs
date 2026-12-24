using System.Runtime.CompilerServices;

namespace Tralys.Tasks;

/// <summary>Starts work nobody awaits without losing what it throws.</summary>
public static class TaskForget
{
    /// <summary>Observes a task nobody awaits, naming the call site and its operation; cancellation and guard deaths are counted rather than reported.</summary>
    public static void Forget(
        this ValueTask task,
        [CallerMemberName] string context = "",
        AwaitLabel label = default
    ) => Observe(task, context, label, onFault: null);

    /// <summary>Handles a fault at the call site instead of the unobserved sink, on the loop it was called on; every fault reaches <paramref name="onFault"/> but an <see cref="AbandonedException"/>: a guard's death, or the stop of the loop it waited on. A fault that comes once the caller's own loop has stopped goes to the sink, and so does what <paramref name="onFault"/> throws.</summary>
    public static void Forget(this ValueTask task, string context, Action<Exception>? onFault) =>
        Observe(task, context, default, onFault);

    /// <inheritdoc cref="Forget(ValueTask, string, AwaitLabel)"/>
    public static void Forget<T>(
        this ValueTask<T> task,
        [CallerMemberName] string context = "",
        AwaitLabel label = default
    ) => Observe(task, context, label, onFault: null);

    /// <inheritdoc cref="Forget(ValueTask, string, Action{Exception})"/>
    public static void Forget<T>(
        this ValueTask<T> task,
        string context,
        Action<Exception>? onFault
    ) => Observe(task, context, default, onFault);

    private static void Observe(
        ValueTask task,
        string context,
        AwaitLabel label,
        Action<Exception>? onFault
    )
    {
        if (task.IsCompleted)
        {
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                Report(e, context, label, onFault);
            }

            return;
        }

        ForgetObserver.Observe(in task, context, label, onFault);
    }

    private static void Observe<T>(
        ValueTask<T> task,
        string context,
        AwaitLabel label,
        Action<Exception>? onFault
    )
    {
        if (task.IsCompleted)
        {
            try
            {
                _ = task.GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                Report(e, context, label, onFault);
            }

            return;
        }

        ForgetObserver<T>.Observe(in task, context, label, onFault);
    }

    private static void Report(
        Exception error,
        string context,
        AwaitLabel label,
        Action<Exception>? onFault
    )
    {
        // Whoever would handle it is gone, so only this may bypass the handler.
        if (onFault is null || error is AbandonedException)
        {
            AsyncFaults.Report(error, context, label);
            return;
        }

        if (AsyncFaults.IsBenign(error))
            AsyncFaults.CountBenign();

        try
        {
            onFault(error);
        }
        catch (Exception e)
        {
            AsyncFaults.Report(e, context, label);
        }
    }

    private sealed record HeldFault(
        Exception Error,
        string Context,
        AwaitLabel Label,
        Action<Exception>? OnFault,
        CapturedContext Home
    )
    {
        public static readonly Action<object?> OnLoop = static s =>
            CallbackState.As<HeldFault>(s).Land();

        public static readonly SendOrPostCallback OnContext = static s =>
            CallbackState.As<HeldFault>(s).Land();

        private void Land() => Report(Error, Context, Label, Home.HasLanded ? OnFault : null);
    }

    private abstract class ForgetObserverBase
    {
        protected readonly Action Continuation;
        private string _context = "";
        private AwaitLabel _label;
        private Action<Exception>? _onFault;
        private CapturedContext _home;

        protected ForgetObserverBase() => Continuation = Run;

        protected void Arm(string context, AwaitLabel label, Action<Exception>? onFault)
        {
            _context = context;
            _label = label;
            _onFault = onFault;
            _home = onFault is null ? default : CapturedContext.Current;
        }

        /// <summary>Copies the task out and recycles before observing it, so a fault cannot strand the observer outside the pool.</summary>
        protected abstract void Drain();

        private void Run()
        {
            var context = _context;
            var label = _label;
            var onFault = _onFault;
            var home = _home;
            _context = "";
            _label = default;
            _onFault = null;
            _home = default;

            try
            {
                Drain();
            }
            catch (Exception e)
            {
                if (home.IsHere)
                    Report(e, context, label, onFault);
                else
                    home.Post(
                        HeldFault.OnLoop,
                        HeldFault.OnContext,
                        new HeldFault(e, context, label, onFault, home),
                        in label
                    );
            }
        }
    }

    private sealed class ForgetObserver : ForgetObserverBase
    {
        private ValueTask _task;

        public static void Observe(
            in ValueTask task,
            string context,
            AwaitLabel label,
            Action<Exception>? onFault
        )
        {
            var observer = HolderPool<ForgetObserver>.Rent();
            observer._task = task;
            observer.Arm(context, label, onFault);
            task.OnAnyThread().GetAwaiter().UnsafeOnCompleted(observer.Continuation);
        }

        protected override void Drain()
        {
            var task = _task;
            _task = default;
            HolderPool<ForgetObserver>.Return(this);
            task.GetAwaiter().GetResult();
        }
    }

    private sealed class ForgetObserver<T> : ForgetObserverBase
    {
        private ValueTask<T> _task;

        public static void Observe(
            in ValueTask<T> task,
            string context,
            AwaitLabel label,
            Action<Exception>? onFault
        )
        {
            var observer = HolderPool<ForgetObserver<T>>.Rent();
            observer._task = task;
            observer.Arm(context, label, onFault);
            task.OnAnyThread().GetAwaiter().UnsafeOnCompleted(observer.Continuation);
        }

        protected override void Drain()
        {
            var task = _task;
            _task = default;
            HolderPool<ForgetObserver<T>>.Return(this);
            _ = task.GetAwaiter().GetResult();
        }
    }
}
