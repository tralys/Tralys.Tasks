using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class PromiseHopTests
{
    private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Hop");

    [Test]
    public async Task A_promise_completed_off_loop_posts_the_resume_to_the_loop()
    {
        var loop = new FakeLoop();
        var promise = PromiseSource<int>.Rent(Label);
        var seen = 0;

        ValueTask task;
        using (loop.EnterLoop())
            task = Consume();

        loop.PretendOffLoop = true;
        await Assert.That(promise.TrySetResult(7)).IsTrue();

        await Assert
            .That(seen)
            .IsEqualTo(0)
            .Because("the resume must post to the loop, not run inline off it");
        await Assert.That(loop.Pending).IsEqualTo(1);
        await Assert.That(loop.PostedLabels).Contains("Test.Hop");

        loop.PretendOffLoop = false;
        loop.Pump();

        await Assert.That(seen).IsEqualTo(7);
        await task;

        async ValueTask Consume() => seen = await promise.TakeTask();
    }

    [Test]
    public async Task A_promise_completed_on_loop_resumes_inline_without_a_post()
    {
        var loop = new FakeLoop();
        var promise = PromiseSource<int>.Rent(Label);
        var seen = 0;

        ValueTask task;
        using (loop.EnterLoop())
        {
            task = Consume();
            var posts = loop.PostCount;

            await Assert.That(promise.TrySetResult(5)).IsTrue();

            await Assert
                .That(seen)
                .IsEqualTo(5)
                .Because("an on-loop completion must resume inline");
            await Assert.That(loop.PostCount).IsEqualTo(posts);
        }

        await task;

        async ValueTask Consume() => seen = await promise.TakeTask();
    }

    [Test]
    public async Task A_promise_awaited_on_loop_A_completed_under_loop_B_posts_to_A()
    {
        var a = new FakeLoop();
        var b = new FakeLoop();
        var promise = PromiseSource<int>.Rent(Label);
        var seen = 0;

        ValueTask task;
        using (a.EnterLoop())
            task = Consume();

        a.PretendOffLoop = true;
        using (b.EnterLoop())
            await Assert.That(promise.TrySetResult(9)).IsTrue();

        await Assert
            .That(seen)
            .IsEqualTo(0)
            .Because("the resume must never run inline on the completing loop");
        await Assert
            .That(b.Pending)
            .IsEqualTo(0)
            .Because("the resume belongs to the awaiting loop, not the completing one");
        await Assert.That(a.Pending).IsEqualTo(1);

        a.PretendOffLoop = false;
        a.Pump();

        await Assert.That(seen).IsEqualTo(9);
        await task;

        async ValueTask Consume() => seen = await promise.TakeTask();
    }

    [Test]
    public async Task An_await_after_SwitchTo_hops_to_the_switched_loop_not_home()
    {
        var home = new FakeLoop();
        var target = new FakeLoop { PretendOffLoop = true };
        var resume = PromiseSource.Rent(Label);
        var tailRan = false;

        ValueTask task;
        using (home.EnterLoop())
            task = Switch();

        await Assert.That(target.Pending).IsEqualTo(1);

        target.PretendOffLoop = false;
        home.PretendOffLoop = true;
        target.Pump();

        target.PretendOffLoop = true;
        await Assert.That(resume.TrySetResult()).IsTrue();

        await Assert
            .That(target.Pending)
            .IsEqualTo(1)
            .Because("the resume must post to the switched loop, not run inline");
        await Assert.That(tailRan).IsFalse();
        await Assert
            .That(home.PostCount)
            .IsEqualTo(0)
            .Because("the switch re-homed the method; later awaits must not hop back");

        target.PretendOffLoop = false;
        target.Pump();

        await Assert.That(tailRan).IsTrue();
        home.PretendOffLoop = false;
        await task;

        async ValueTask Switch()
        {
            await target.SwitchTo(Label);
            await resume.TakeTask();
            tailRan = true;
        }
    }

    [Test]
    public async Task SwitchTo_the_loop_it_is_already_on_does_not_suspend()
    {
        var loop = new FakeLoop();
        var landed = false;

        ValueTask task;
        using (loop.EnterLoop())
        {
            task = Switch();

            await Assert
                .That(landed)
                .IsTrue()
                .Because("SwitchTo must complete inline when already on the loop");
            await Assert.That(loop.PostCount).IsEqualTo(0);
            await Assert.That(loop.Pending).IsEqualTo(0);
        }

        await Assert.That(task.IsCompleted).IsTrue();
        await task;

        async ValueTask Switch()
        {
            await loop.SwitchTo(Label);
            landed = true;
        }
    }

    [Test]
    public async Task SwitchTo_a_loop_that_shares_the_thread_lands_in_its_pump()
    {
        var (target, other) = (new FakeLoop(), new FakeLoop());
        SynchronizationContext? landedUnder = null;

        using (other.EnterLoop())
            Switch().Forget();
        var isEarly = landedUnder is not null;
        target.Pump();

        await Assert.That(isEarly).IsFalse();
        await Assert.That(landedUnder).IsEqualTo(target.Context);

        async ValueTask Switch()
        {
            await target.SwitchTo(Label);
            landedUnder = SynchronizationContext.Current;
        }
    }

    [Test]
    public async Task An_async_local_survives_a_hop_from_a_foreign_thread()
    {
        var loop = new FakeLoop();
        var ambient = new AsyncLocal<int>();
        var promise = PromiseSource.Rent(Label);
        var seen = -1;

        ValueTask task;
        using (loop.EnterLoop())
            task = Run();

        var completed = new ManualResetEventSlim();

        // Unsafe on purpose: Task.Run would flow this thread's context and prove nothing.
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                promise.TrySetResult();
                completed.Set();
            },
            null
        );

        await Assert.That(completed.Wait(TimeSpan.FromSeconds(5))).IsTrue();
        await Assert.That(loop.Pending).IsEqualTo(1);

        loop.Pump();

        await Assert
            .That(seen)
            .IsEqualTo(7)
            .Because("ExecutionContext flows across the hop like anywhere else in .NET");
        await task;

        async ValueTask Run()
        {
            ambient.Value = 7;
            await promise.TakeTask();
            seen = ambient.Value;
        }
    }

    [Test]
    public async Task A_promise_completed_off_thread_posts_the_resume_to_a_foreign_context()
    {
        var context = new RecordingContext();
        var promise = PromiseSource<int>.Rent(Label);
        var seen = 0;

        ValueTask task;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            task = Consume();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        var completed = new ManualResetEventSlim();
        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                promise.TrySetResult(7);
                completed.Set();
            },
            null
        );

        await Assert.That(completed.Wait(TimeSpan.FromSeconds(5))).IsTrue();
        await Assert
            .That(seen)
            .IsEqualTo(0)
            .Because("the resume belongs to the context that awaited, not the completing thread");
        await Assert.That(context.Posted.Count).IsEqualTo(1);

        context.RunPosted();

        await Assert.That(seen).IsEqualTo(7);
        await task;

        async ValueTask Consume() => seen = await promise.TakeTask();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task What_a_foreign_context_awaits_resumes_inline_only_while_that_context_is_current(
        bool isCurrent
    )
    {
        var context = new RecordingContext();
        var promise = PromiseSource<int>.Rent(Label);
        var isInline = false;
        var owner = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            var waiting = Wait();
            if (!isCurrent)
                SynchronizationContext.SetSynchronizationContext(null);

            promise.TrySetResult(1);
            isInline = waiting.IsCompleted;
        });
        owner.Start();
        owner.Join();

        await Assert.That(isInline).IsEqualTo(isCurrent);
        await Assert.That(context.Posted.Count).IsEqualTo(isCurrent ? 0 : 1);

        async Task Wait() => await promise.TakeTask();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Awaits_that_each_settle_the_next_all_resume_however_little_stack_there_is(
        bool isOnLoop
    )
    {
        const int Links = 5_000;
        const int StackSize = 256 * 1024;
        var loop = new FakeLoop();
        var links = new Promise[Links];
        for (var i = 0; i < Links; i++)
            links[i] = PromiseSource.Rent(Label);
        using var isOver = new ManualResetEventSlim();
        var chain = new Thread(
            () =>
            {
                using (isOnLoop ? loop.EnterLoop() : default)
                {
                    for (var i = 0; i < Links; i++)
                        Follow(i).Forget();
                    links[0].TrySetResult();
                }

                while (loop.Pending > 0)
                    loop.Pump();
            },
            StackSize
        );
        chain.Start();
        chain.Join();

        await Assert.That(isOver.Wait(TimeSpan.FromSeconds(30))).IsTrue();

        async ValueTask Follow(int i)
        {
            await links[i].TakeTask();
            if (i == Links - 1)
                isOver.Set();
            else
                links[i + 1].TrySetResult();
        }
    }

    [Test]
    public async Task What_a_task_scheduler_awaits_resumes_on_that_scheduler()
    {
        var scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
        var promise = PromiseSource<int>.Rent(Label);
        var isWaiting = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var resumed = Task
            .Factory.StartNew(Wait, CancellationToken.None, TaskCreationOptions.None, scheduler)
            .Unwrap();
        await isWaiting.Task;

        var settling = new Thread(() => promise.TrySetResult(1));
        settling.Start();
        settling.Join();

        await Assert.That(await resumed).IsSameReferenceAs(scheduler);

        async Task<TaskScheduler> Wait()
        {
            var task = promise.TakeTask();
            isWaiting.SetResult();
            await task;
            return TaskScheduler.Current;
        }
    }

    [Test]
    public async Task A_reply_that_lands_after_the_stop_abandons_its_await_and_a_survivor_keeps_it()
    {
        var loop = new FakeLoop();
        var bare = PromiseSource<int>.Rent(Label);
        var kept = PromiseSource<int>.Rent(Label);
        var nested = new TaskCompletionSource<int>();
        var subject = new Subject();
        Task<int> abandoned;
        Task<Survival<int>> survived;
        Task<int> guarded;
        using (loop.EnterLoop())
        {
            abandoned = Bare();
            survived = Kept();
            guarded = Guarded();
        }

        loop.Stop();
        bare.TrySetResult(1);
        kept.TrySetResult(2);
        nested.SetResult(3);

        await Assert.That(async () => await abandoned).Throws<AbandonedException>();
        await Assert.That(await survived).IsEqualTo(new Survival<int>(2, Alive: false));
        await Assert.That(async () => await guarded).Throws<AbandonedException>();

        async Task<int> Bare() => await bare.TakeTask();
        async Task<Survival<int>> Kept() => await kept.TakeTask().Surviving(subject);
        async Task<int> Guarded() => await new ValueTask<int>(nested.Task).While(subject);
    }

    [Test]
    public async Task An_await_that_begins_once_its_loop_has_stopped_goes_on()
    {
        var loop = new FakeLoop();
        var promise = PromiseSource<int>.Rent(Label);
        Task<int> closing;
        using (loop.EnterLoop())
        {
            loop.Stop();
            closing = Close();
        }

        promise.TrySetResult(7);

        await Assert.That(await closing).IsEqualTo(7);

        async Task<int> Close() => await promise.TakeTask();
    }

    [Test]
    public async Task An_awaiter_told_to_flow_the_execution_context_does_across_a_hop()
    {
        var loop = new FakeLoop { PretendOffLoop = true };
        var ambient = new AsyncLocal<int>();
        var promise = PromiseSource.Rent(Label);
        List<int> seen = [];
        using (loop.EnterLoop())
        {
            ambient.Value = 7;
            promise.TakeTask().GetAwaiter().OnCompleted(() => seen.Add(ambient.Value));
            loop.SwitchTo(Label).GetAwaiter().OnCompleted(() => seen.Add(ambient.Value));
            ambient.Value = 0;
        }

        promise.TrySetResult();
        loop.PretendOffLoop = false;
        loop.Pump();

        await Assert.That(seen).IsEquivalentTo([7, 7]);
    }

    private sealed class Subject : IAlive
    {
        public bool IsAlive => true;
    }

    [Test]
    public async Task OnAnyThread_opts_out_of_the_hop()
    {
        var loop = new FakeLoop();
        var promise = PromiseSource.Rent(Label);
        var ran = false;

        ValueTask task;
        using (loop.EnterLoop())
            task = Leave();

        loop.PretendOffLoop = true;
        await Assert.That(promise.TrySetResult()).IsTrue();

        await Assert
            .That(ran)
            .IsTrue()
            .Because("OnAnyThread resumes wherever the promise completed");
        await Assert.That(loop.PostCount).IsEqualTo(0).Because("OnAnyThread opts out of the hop");

        loop.PretendOffLoop = false;
        await task;

        async ValueTask Leave()
        {
            await promise.TakeTask().OnAnyThread();
            ran = true;
        }
    }

    [Test]
    public async Task A_raw_Task_yield_under_the_loop_context_posts_to_the_loop()
    {
        var loop = new FakeLoop();
        var ran = false;

        ValueTask task;
        using (loop.EnterLoop())
            task = Yielded();

        await Assert
            .That(loop.Pending)
            .IsEqualTo(1)
            .Because("the BCL posts through SynchronizationContext.Current");

        loop.Pump();

        await Assert.That(ran).IsTrue();
        await task;

        async ValueTask Yielded()
        {
            await Task.Yield();
            ran = true;
        }
    }

    [Test]
    public async Task A_pump_hop_leaves_the_loop_a_Task_hop_would_come_back_to()
    {
        var loop = new FakeLoop();
        var pumps = new ThreadedPumpHost();
        var landedOn = new TaskCompletionSource<SynchronizationContext?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        ValueTask hop;
        using (loop.EnterLoop())
            hop = Hop();

        await Assert.That(await landedOn.Task).IsNull();
        await Assert
            .That(loop.PostCount)
            .IsEqualTo(0)
            .Because("the whole point is not to post back to the loop");
        await hop;

        async ValueTask Hop()
        {
            await pumps.SwitchTo("hop");
            landedOn.SetResult(SynchronizationContext.Current);
        }
    }

    private sealed class RecordingContext : SynchronizationContext
    {
        public List<(SendOrPostCallback Callback, object? State)> Posted { get; } = [];

        public override void Post(SendOrPostCallback d, object? state) => Posted.Add((d, state));

        public void RunPosted()
        {
            foreach (var (callback, state) in Posted)
                callback(state);
            Posted.Clear();
        }
    }
}
