using System.Diagnostics;

namespace Tralys.Tasks.Testing;

/// <summary>A posted continuation runs exactly once, in the order posted and one at a time, whatever else happens. Which thread that is goes untested, as loops legitimately differ there.</summary>
public static class LoopContract
{
    private static readonly AwaitLabel Label = AwaitLabel.Create("Contract.Post");

    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ShortDrainBudget = TimeSpan.FromMilliseconds(50);

    private static readonly TimeSpan BoundedStopTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan SlowWorkDuration = TimeSpan.FromMilliseconds(20);

    private static readonly Action<object?> SlowWork = static _ => Thread.Sleep(SlowWorkDuration);

    private static readonly Action<object?> ThrowingWork = static _ =>
        throw new InvalidOperationException("ran");

    /// <summary>Runs every case against a fresh harness each, and names the one that fails. A case opens a
    /// <see cref="FaultSink"/>, so the calling test carries <c>[NotInParallel(FaultSink.IsolationKey)]</c>.</summary>
    public static void Verify(Func<LoopHarness> newHarness)
    {
        ArgumentNullException.ThrowIfNull(newHarness);

        Run(nameof(ContextNamesItsLoop), newHarness, ContextNamesItsLoop);
        VerifyForwarding(newHarness);
    }

    /// <summary>Every case bar <c>ContextNamesItsLoop</c>: a decorator hands out the context of the loop behind it. A
    /// case opens a <see cref="FaultSink"/>, so the calling test carries
    /// <c>[NotInParallel(FaultSink.IsolationKey)]</c>.</summary>
    public static void VerifyForwarding(Func<LoopHarness> newHarness)
    {
        ArgumentNullException.ThrowIfNull(newHarness);

        Run(nameof(PostRunsExactlyOnce), newHarness, PostRunsExactlyOnce);
        Run(nameof(PumpRunsEverythingAdmitted), newHarness, PumpRunsEverythingAdmitted);
        Run(nameof(PostsRunInOrder), newHarness, PostsRunInOrder);
        Run(nameof(OnlyTheLoopsOwnThreadIsOnIt), newHarness, OnlyTheLoopsOwnThreadIsOnIt);
        Run(nameof(StopRunsQueuedWork), newHarness, StopRunsQueuedWork);
        Run(nameof(StopDrainsFollowUpWork), newHarness, StopDrainsFollowUpWork);
        Run(nameof(PostAfterStopStillRuns), newHarness, PostAfterStopStillRuns);
        Run(
            nameof(ThrowingContinuationLosesNothingBehindIt),
            newHarness,
            ThrowingContinuationLosesNothingBehindIt
        );
        Run(nameof(ContextIsStable), newHarness, ContextIsStable);
        Run(nameof(StopSettlesArmedTimers), newHarness, StopSettlesArmedTimers);
        Run(nameof(StopDrainsTimerSettlementWork), newHarness, StopDrainsTimerSettlementWork);
        Run(nameof(TimerArmedAfterStopCancels), newHarness, TimerArmedAfterStopCancels);
        Run(nameof(StopStaysWithinItsDrainBudget), newHarness, StopStaysWithinItsDrainBudget);
        Run(nameof(TimerArmedByTheDrainSettles), newHarness, TimerArmedByTheDrainSettles);
        Run(
            nameof(ThrowingSettlementDoesNotAbortTheStop),
            newHarness,
            ThrowingSettlementDoesNotAbortTheStop
        );
        Run(nameof(ThrowingDueTimerStrandsNoOther), newHarness, ThrowingDueTimerStrandsNoOther);
        Run(
            nameof(ContinuationRunsUnderTheLoopsContext),
            newHarness,
            ContinuationRunsUnderTheLoopsContext
        );
        Run(nameof(TimerSettlesUnderTheLoopsContext), newHarness, TimerSettlesUnderTheLoopsContext);
        Run(
            nameof(DueTimerFiresOnceAndIsNotResettledByTheStop),
            newHarness,
            DueTimerFiresOnceAndIsNotResettledByTheStop
        );
        Run(
            nameof(StopFromAContinuationOnTheLoopDrains),
            newHarness,
            StopFromAContinuationOnTheLoopDrains
        );
        Run(
            nameof(StopWaitsForTheContinuationUnderWay),
            newHarness,
            StopWaitsForTheContinuationUnderWay
        );
        PostRacingStopIsNeverDropped(newHarness);
        StopRacingStopRunsWorkOnOneThread(newHarness);
    }

    /// <summary>An admitted continuation runs on the next pump, and never a second time.</summary>
    private static void PostRunsExactlyOnce(LoopHarness harness)
    {
        var probe = new LoopProbe();
        harness.Loop.Post(LoopProbe.Callback, probe, in Label);

        harness.Pump();
        Expect(probe.Ran == 1, $"expected one run, saw {probe.Ran}");

        harness.Pump();
        Expect(probe.Ran == 1, $"a second pump ran it again ({probe.Ran} runs)");
    }

    /// <summary>Every case that pumps rests on this: a pump bounded by time runs whatever the machine's load lets it, so the cases behind it pass or fail with that load.</summary>
    private static void PumpRunsEverythingAdmitted(LoopHarness harness)
    {
        var behind = new LoopProbe();
        harness.Loop.Post(SlowWork, null, in Label);
        harness.Loop.Post(LoopProbe.Callback, behind, in Label);

        harness.Pump();

        Expect(
            behind.Ran == 1,
            $"work queued behind a {SlowWorkDuration.TotalMilliseconds}ms continuation ran "
                + $"{behind.Ran} times on the pump; the pump is bounded by time"
        );
    }

    private static void PostsRunInOrder(LoopHarness harness)
    {
        var pumped = new OrderProbe();
        pumped.PostAll(harness.Loop);
        harness.Pump();
        Expect(pumped.IsInOrder, "the pump ran posts in another order than they were made in");

        var drained = new OrderProbe();
        drained.PostAll(harness.Loop);
        harness.Stop();
        Expect(drained.IsInOrder, "the stop drained posts in another order than they were made in");
    }

    private static void OnlyTheLoopsOwnThreadIsOnIt(LoopHarness harness)
    {
        var beside = new BesideProbe(harness.Loop);
        harness.Loop.Post(BesideProbe.Callback, beside, in Label);
        harness.Pump();
        Expect(beside.Ran, "the pump did not run the continuation");
        Expect(!beside.OnLoop, "IsOnLoop was true on a thread beside the one running the loop");

        harness.Stop();
        var late = new ContextProbe(harness.Loop);
        harness.Loop.Post(ContextProbe.Callback, late, in Label);
        WaitUntil(() => late.Ran, "a continuation posted after the stop never ran");
        Expect(!late.OnLoop, "IsOnLoop was true for a continuation posted after the stop");
    }

    private static void StopRunsQueuedWork(LoopHarness harness)
    {
        var probe = new LoopProbe();
        harness.Loop.Post(LoopProbe.Callback, probe, in Label);

        harness.Stop();

        Expect(
            probe.Ran == 1,
            $"work queued before the stop ran {probe.Ran} times; its awaiter is stranded or doubled"
        );
    }

    /// <summary>Work the drain queues is drained in turn on the stopping thread; a loop that fences first pushes it to the pool to race teardown.</summary>
    private static void StopDrainsFollowUpWork(LoopHarness harness)
    {
        var second = new LoopProbe();
        var third = new LoopProbe();
        var loop = harness.Loop;

        loop.Post(
            static (object? s) =>
            {
                var (l, a, b) = CallbackState.As<(ILoop, LoopProbe, LoopProbe)>(s);
                l.Post(
                    static (object? inner) =>
                    {
                        var (l2, b2) = CallbackState.As<(ILoop, LoopProbe)>(inner);
                        l2.Post(LoopProbe.Callback, b2, in Label);
                    },
                    (l, b),
                    in Label
                );
                LoopProbe.Callback(a);
            },
            (loop, second, third),
            in Label
        );

        harness.Stop();

        Expect(
            second.Ran == 1,
            $"work queued by the drain ran {second.Ran} times before Stop returned; the fence closed early"
        );
        Expect(
            third.Ran == 1,
            $"work queued two levels into the drain ran {third.Ran} times before Stop returned"
        );
    }

    /// <summary>Post is total: even after the stop, a continuation still runs somewhere, exactly once.</summary>
    private static void PostAfterStopStillRuns(LoopHarness harness)
    {
        harness.Stop();

        var probe = new LoopProbe();
        harness.Loop.Post(LoopProbe.Callback, probe, in Label);

        WaitUntil(
            () => probe.Ran >= 1,
            "a continuation posted after the stop never ran; its awaiter is pending forever"
        );
        Expect(probe.Ran == 1, $"a post-stop continuation ran {probe.Ran} times");
    }

    /// <summary>A throwing continuation is one awaiter's failure. Whether the loop reports it or lets it out of the pump is its own affair.</summary>
    private static void ThrowingContinuationLosesNothingBehindIt(LoopHarness harness)
    {
        var pumped = new LoopProbe();
        var drained = new LoopProbe();

        using (FaultSink.Collecting())
        {
            harness.Loop.Post(ThrowingWork, null, in Label);
            harness.Loop.Post(LoopProbe.Callback, pumped, in Label);
            LettingOut(harness.Pump);
            harness.Pump();

            harness.Loop.Post(ThrowingWork, null, in Label);
            harness.Loop.Post(LoopProbe.Callback, drained, in Label);
            LettingOut(harness.Stop);
        }

        Expect(
            pumped.Ran == 1,
            $"work queued behind a throwing continuation ran {pumped.Ran} times on the pump"
        );
        Expect(
            drained.Ran == 1,
            $"work queued behind a throwing continuation ran {drained.Ran} times in the stop's drain"
        );
    }

    /// <summary>The context is the loop's identity for awaits; minting one per read would break the hop's reference comparison.</summary>
    private static void ContextIsStable(LoopHarness harness)
    {
        var context = harness.Loop.Context;
        Expect(context is not null, "the loop has no synchronization context");
        Expect(
            ReferenceEquals(context, harness.Loop.Context),
            "the loop mints a fresh context per read"
        );
    }

    /// <summary>A loop that owns its context is the loop that context names.</summary>
    private static void ContextNamesItsLoop(LoopHarness harness)
    {
        Expect(
            ReferenceEquals(harness.Loop.Context.Loop, harness.Loop),
            "the loop's context points at a different loop"
        );
    }

    /// <summary>The stop settles armed timers, cancelling one nowhere near due; armed from a post, since several loops only accept timers on their own thread.</summary>
    private static void StopSettlesArmedTimers(LoopHarness harness)
    {
        var probe = new TimerProbe();
        ArmOnLoop(harness, probe);
        Expect(probe.Settled == 0, "a far-future timer settled while the loop was live");

        harness.Stop();

        Expect(
            probe.Settled == 1,
            $"an armed timer was settled {probe.Settled} times by the stop; "
                + "its awaiter is stranded or doubled"
        );
        Expect(
            probe.Fired == 0,
            "a timer nowhere near due fired at the stop instead of cancelling"
        );
    }

    /// <summary>Settling a timer posts its awaiter's resume, which has to land in the drain, not behind the fence meant to precede it.</summary>
    private static void StopDrainsTimerSettlementWork(LoopHarness harness)
    {
        var resumed = new LoopProbe();
        var settling = new PostingTimer(harness.Loop, resumed);
        ArmOnLoop(harness, settling);

        harness.Stop();

        Expect(
            resumed.Ran == 1,
            $"the continuation a timer's settlement posted ran {resumed.Ran} times before Stop "
                + "returned; the timers settle behind the fence"
        );
    }

    /// <summary>A stopped loop cancels a newly armed timer rather than refusing it: the arming code runs off the loop, where a throw has nowhere to go.</summary>
    private static void TimerArmedAfterStopCancels(LoopHarness harness)
    {
        harness.Stop();

        var probe = new TimerProbe();
        harness.Loop.PostAfter(TimeSpan.FromHours(1), probe, in Label);

        Expect(
            probe.Settled == 1,
            $"a timer armed on a stopped loop was settled {probe.Settled} times; its awaiter is "
                + "stranded or doubled"
        );
        Expect(probe.Fired == 0, "a timer armed on a stopped loop fired instead of cancelling");
    }

    /// <summary>The drain is bounded: work that requeues itself would otherwise keep an unbudgeted loop's stop from ever returning. What the budget leaves is still owed its run, and an armed timer its settlement.</summary>
    private static void StopStaysWithinItsDrainBudget(LoopHarness harness)
    {
        if (!harness.TrySetDrainBudget(ShortDrainBudget))
            return;

        var armed = new TimerProbe();
        ArmOnLoop(harness, armed);

        var runaway = new RequeueingWork(harness.Loop);
        runaway.Post();

        var stopping = OnItsOwnThread(harness.Stop);
        var bounded = stopping.Wait(BoundedStopTimeout);

        // Unhalted, the chain outlives the harness on a pool thread.
        runaway.Halt();

        Expect(
            stopping.Wait(SettleTimeout),
            "Stop never returned, even once the work stopped requeueing itself"
        );
        Expect(
            bounded,
            $"work that requeues itself kept Stop draining past its "
                + $"{ShortDrainBudget.TotalMilliseconds}ms budget"
        );
        Expect(runaway.Steps > 0, "the drain ran none of the work queued before the stop");
        Expect(
            armed.Settled == 1,
            $"a stop that ran out of budget settled an armed timer {armed.Settled} times; its "
                + "awaiter is stranded or doubled"
        );
        WaitUntil(
            () => runaway.Steps == runaway.Posted,
            "a continuation still queued as the drain's budget ran out never ran; its awaiter is "
                + "pending forever"
        );
    }

    /// <summary>A timer armed by a continuation the stop drains is owed the same settlement, or its awaiter is pending forever.</summary>
    private static void TimerArmedByTheDrainSettles(LoopHarness harness)
    {
        var probe = new TimerProbe();
        var arm = new ArmTimer(harness.Loop, probe);

        harness.Loop.Post(ArmTimer.Callback, arm, in Label);
        harness.Stop();

        Expect(arm.Armed, "the drain did not run the continuation that arms the timer");
        Expect(
            probe.Settled == 1,
            $"a timer armed by the drain was settled {probe.Settled} times; its awaiter is stranded "
                + "or doubled"
        );
        Expect(probe.Fired == 0, "a timer armed by the drain fired instead of cancelling");
    }

    /// <summary>A throwing settlement is one timer's failure, not the stop's: the other timers are settled and the fence still closes.</summary>
    private static void ThrowingSettlementDoesNotAbortTheStop(LoopHarness harness)
    {
        // On both sides, as loops settle in different orders.
        var (before, after) = (new TimerProbe(), new TimerProbe());
        ArmOnLoop(harness, before);
        ArmOnLoop(harness, new ThrowingTimer());
        ArmOnLoop(harness, after);

        // Unsunk, the settlement's fault fails fast; this case absorbs it.
        using (FaultSink.Collecting())
        {
            try
            {
                harness.Stop();
            }
            catch (Exception e) when (e is not LoopContractException)
            {
                throw new LoopContractException(
                    $"a throwing timer settlement escaped the stop as {e.GetType().Name}, so the "
                        + "fence never closed"
                );
            }
        }

        Expect(
            before.Settled == 1 && after.Settled == 1,
            $"timers armed around one whose settlement threw were settled {before.Settled} and "
                + $"{after.Settled} times; their awaiters are stranded or doubled"
        );

        var probe = new LoopProbe();
        harness.Loop.Post(LoopProbe.Callback, probe, in Label);

        WaitUntil(
            () => probe.Ran >= 1,
            "a continuation posted after a stop whose settlement threw never ran; its awaiter is "
                + "pending forever"
        );
    }

    /// <summary>What a timer throws as it fires is no other timer's loss.</summary>
    private static void ThrowingDueTimerStrandsNoOther(LoopHarness harness)
    {
        var delay = TimeSpan.FromSeconds(1);
        var (before, after) = (new TimerProbe(), new TimerProbe());
        ArmOnLoop(harness, before, delay);
        ArmOnLoop(harness, new ThrowingTimer(), delay);
        ArmOnLoop(harness, after, delay);

        using (FaultSink.Collecting())
        {
            LettingOut(() => harness.Advance(delay * 2));
            LettingOut(harness.Pump);
            harness.Pump();
        }

        Expect(
            before.Fired == 1 && after.Fired == 1,
            $"timers due with one that threw as it fired went off {before.Fired} and {after.Fired} "
                + "times; their awaiters are stranded or doubled"
        );
    }

    /// <summary>A continuation runs with the loop's context installed and <c>IsOnLoop</c> true — the two reads the hop rests on.</summary>
    private static void ContinuationRunsUnderTheLoopsContext(LoopHarness harness)
    {
        var pumped = new ContextProbe(harness.Loop);
        harness.Loop.Post(ContextProbe.Callback, pumped, in Label);
        harness.Pump();

        Expect(pumped.Ran, "the pump did not run the continuation");
        Expect(
            pumped.ContextMatched,
            "a pumped continuation ran without the loop's context installed"
        );
        Expect(pumped.OnLoop, "a pumped continuation ran with IsOnLoop false");

        var drained = new ContextProbe(harness.Loop);
        harness.Loop.Post(ContextProbe.Callback, drained, in Label);
        harness.Stop();

        Expect(drained.Ran, "the stop did not drain the continuation");
        Expect(
            drained.ContextMatched,
            "a continuation the stop drained ran without the loop's context installed"
        );
        Expect(drained.OnLoop, "a continuation the stop drained ran with IsOnLoop false");
    }

    /// <summary>A settlement resumes its awaiter inline where the loop's context is installed, and what that awaiter awaits next resumes on the context it finds.</summary>
    private static void TimerSettlesUnderTheLoopsContext(LoopHarness harness)
    {
        var delay = TimeSpan.FromSeconds(1);
        var fired = new ContextProbe(harness.Loop);
        ArmOnLoop(harness, fired, delay);
        harness.Advance(delay * 2);
        harness.Pump();

        Expect(fired.Ran, "a due timer did not fire on the pump after its delay");
        Expect(fired.ContextMatched, "a timer fired without the loop's context installed");
        Expect(fired.OnLoop, "a timer fired with IsOnLoop false");

        var cancelled = new ContextProbe(harness.Loop);
        ArmOnLoop(harness, cancelled);
        harness.Stop();

        Expect(cancelled.Ran, "the stop did not settle an armed timer");
        Expect(
            cancelled.ContextMatched,
            "the stop cancelled a timer without the loop's context installed"
        );
        Expect(cancelled.OnLoop, "the stop cancelled a timer with IsOnLoop false");
    }

    private static void DueTimerFiresOnceAndIsNotResettledByTheStop(LoopHarness harness)
    {
        var probe = new TimerProbe();
        ArmOnLoop(harness, probe, TimeSpan.FromSeconds(1));

        harness.Advance(TimeSpan.FromSeconds(2));
        harness.Pump();

        Expect(
            probe.Fired == 1,
            $"a due timer fired {probe.Fired} times on the pump after its delay"
        );
        Expect(
            probe.Canceled == 0,
            "a due timer was cancelled on the pump that should have fired it"
        );

        harness.Stop();

        Expect(
            probe.Settled == 1,
            $"a timer that had already fired was settled again by the stop ({probe.Settled} settlements)"
        );
    }

    /// <summary>Stopping from a continuation on the loop, the production path, drains what was queued around it and returns.</summary>
    private static void StopFromAContinuationOnTheLoopDrains(LoopHarness harness)
    {
        var before = new LoopProbe();
        var stopper = new Stopper(harness);
        var after = new LoopProbe();

        harness.Loop.Post(LoopProbe.Callback, before, in Label);
        harness.Loop.Post(Stopper.Callback, stopper, in Label);
        harness.Loop.Post(LoopProbe.Callback, after, in Label);

        if (harness.PumpsItself)
        {
            WaitUntil(
                () => stopper.Returned,
                "a stop called from a continuation on the loop never returned"
            );
        }
        else
        {
            var pumping = OnItsOwnThread(harness.Pump);
            Expect(
                pumping.Wait(SettleTimeout),
                "a stop called from a continuation on the loop never returned; the pump deadlocked"
            );
            Expect(stopper.Returned, "the continuation that stopped the loop did not run");
        }

        Expect(before.Ran == 1, $"work queued ahead of an on-loop stop ran {before.Ran} times");

        WaitUntil(() => after.Ran >= 1, "work queued behind an on-loop stop never ran");
        Expect(after.Ran == 1, $"work queued behind an on-loop stop ran {after.Ran} times");
    }

    private static void StopWaitsForTheContinuationUnderWay(LoopHarness harness)
    {
        const int Behind = 8;

        var probe = new LoopOverlapProbe();
        harness.Loop.Post(LoopOverlapProbe.HoldingCallback, probe, in Label);
        var pumping = harness.PumpsItself ? Task.CompletedTask : OnItsOwnThread(harness.Pump);
        Expect(probe.IsHeld.Wait(SettleTimeout), "the pump did not run the continuation");

        // Once it is held: a pump may have taken all that was queued before.
        for (var i = 0; i < Behind; i++)
            harness.Loop.Post(LoopOverlapProbe.Callback, probe, in Label);
        var stopping = OnItsOwnThread(harness.Stop);

        Expect(
            Task.WaitAll([pumping, stopping], SettleTimeout),
            "a pump and a stop from another thread did not both return"
        );
        WaitUntil(
            () => probe.Ran > Behind,
            "work queued before a stop from another thread was dropped; its awaiter is pending forever"
        );
        Expect(
            probe.Ran == Behind + 1,
            $"{probe.Ran - Behind - 1} continuations ran more than once"
        );
        Expect(
            !probe.Overlapped,
            "a stop drained the loop beside the continuation a pump had under way; gameplay is unlocked"
        );
    }

    private static void LettingOut(Action drive)
    {
        try
        {
            drive();
        }
        catch (Exception e) when (e is not LoopContractException) { }
    }

    private static void ArmOnLoop(LoopHarness harness, ILoopTimer timer, TimeSpan? delay = null)
    {
        var arm = new ArmTimer(harness.Loop, timer, delay);

        harness.Loop.Post(ArmTimer.Callback, arm, in Label);
        harness.Pump();

        Expect(arm.Armed, "a live loop failed to arm a timer from its own thread");
    }

    private sealed class ArmTimer(ILoop loop, ILoopTimer timer, TimeSpan? delay = null)
    {
        public static readonly Action<object?> Callback = static s =>
            CallbackState.As<ArmTimer>(s).Arm();

        private int _armed;

        public bool Armed => Volatile.Read(ref _armed) == 1;

        private void Arm()
        {
            loop.PostAfter(delay ?? TimeSpan.FromHours(1), timer, in Label);
            Volatile.Write(ref _armed, 1);
        }
    }

    private sealed class ThrowingTimer : ILoopTimer
    {
        public void Fire() => throw new InvalidOperationException("settled");

        public void Cancel() => throw new InvalidOperationException("settled");
    }

    private sealed class ContextProbe(ILoop loop) : ILoopTimer
    {
        public static readonly Action<object?> Callback = static s =>
            CallbackState.As<ContextProbe>(s).Mark();

        private int _ran;
        private int _contextMatched;
        private int _onLoop;

        public bool Ran => Volatile.Read(ref _ran) == 1;

        public bool ContextMatched => Volatile.Read(ref _contextMatched) == 1;

        public bool OnLoop => Volatile.Read(ref _onLoop) == 1;

        public void Fire() => Mark();

        public void Cancel() => Mark();

        private void Mark()
        {
            Volatile.Write(
                ref _contextMatched,
                ReferenceEquals(SynchronizationContext.Current, loop.Context) ? 1 : 0
            );
            Volatile.Write(ref _onLoop, loop.IsOnLoop ? 1 : 0);
            Volatile.Write(ref _ran, 1);
        }
    }

    private sealed class OrderProbe
    {
        private const int Posts = 16;

        private static readonly Action<object?> Callback = static s =>
        {
            var (probe, place) = CallbackState.As<(OrderProbe, int)>(s);
            lock (probe._ran)
                probe._ran.Add(place);
        };

        private readonly List<int> _ran = [];

        public bool IsInOrder
        {
            get
            {
                lock (_ran)
                    return _ran.SequenceEqual(Enumerable.Range(0, Posts));
            }
        }

        public void PostAll(ILoop loop)
        {
            for (var i = 0; i < Posts; i++)
                loop.Post(Callback, (this, i), in Label);
        }
    }

    private sealed class BesideProbe(ILoop loop)
    {
        public static readonly Action<object?> Callback = static s =>
            CallbackState.As<BesideProbe>(s).Look();

        private int _ran;
        private int _onLoop;

        public bool Ran => Volatile.Read(ref _ran) == 1;

        public bool OnLoop => Volatile.Read(ref _onLoop) == 1;

        private void Look()
        {
            var looking = OnItsOwnThread(() => Volatile.Write(ref _onLoop, loop.IsOnLoop ? 1 : 0));
            if (looking.Wait(SettleTimeout))
                Volatile.Write(ref _ran, 1);
        }
    }

    private sealed class Stopper(LoopHarness harness)
    {
        public static readonly Action<object?> Callback = static s =>
            CallbackState.As<Stopper>(s).Run();

        private int _returned;

        public bool Returned => Volatile.Read(ref _returned) == 1;

        private void Run()
        {
            harness.Stop();
            Volatile.Write(ref _returned, 1);
        }
    }

    /// <summary>Settles the way a real delay does: by posting its awaiter's resume to the loop.</summary>
    private sealed class PostingTimer(ILoop loop, LoopProbe resumed) : ILoopTimer
    {
        public void Fire() => Resume();

        public void Cancel() => Resume();

        private void Resume() => loop.Post(LoopProbe.Callback, resumed, in Label);
    }

    private sealed class RequeueingWork(ILoop loop)
    {
        private static readonly Action<object?> Callback = static s =>
            CallbackState.As<RequeueingWork>(s).Step();

        private int _halted;
        private int _posted;
        private int _steps;

        public int Posted => Volatile.Read(ref _posted);

        public int Steps => Volatile.Read(ref _steps);

        public void Post()
        {
            Interlocked.Increment(ref _posted);
            loop.Post(Callback, this, in Label);
        }

        public void Halt() => Volatile.Write(ref _halted, 1);

        private void Step()
        {
            Interlocked.Increment(ref _steps);
            Thread.SpinWait(2_000);

            if (Volatile.Read(ref _halted) == 0)
                Post();
        }
    }

    /// <summary>A poster racing the stop must not land work behind the drain; repeated on fresh harnesses, as the window is a few instructions wide.</summary>
    private static void PostRacingStopIsNeverDropped(Func<LoopHarness> newHarness) =>
        Repeat(nameof(PostRacingStopIsNeverDropped), 50, newHarness, RaceOneRound);

    private static void RaceOneRound(LoopHarness harness)
    {
        const int Posters = 4;
        const int Each = 250;

        var probes = new LoopProbe[Posters * Each];
        for (var i = 0; i < probes.Length; i++)
            probes[i] = new LoopProbe();

        var start = new ManualResetEventSlim();

        var posting = new Task[Posters];
        for (var p = 0; p < Posters; p++)
        {
            var slot = p;
            posting[slot] = OnItsOwnThread(() =>
            {
                start.Wait();
                for (var i = 0; i < Each; i++)
                    harness.Loop.Post(LoopProbe.Callback, probes[(slot * Each) + i], in Label);
            });
        }

        var stopping = OnItsOwnThread(() =>
        {
            start.Wait();
            harness.Stop();
        });

        start.Set();

        // A deadlocking Post or Stop is what this case catches; unbounded, it would hang the run.
        Expect(Task.WaitAll(posting, SettleTimeout), "posting threads did not finish");
        Expect(stopping.Wait(SettleTimeout), "Stop did not return");

        WaitUntil(
            () =>
            {
                foreach (var probe in probes)
                    if (probe.Ran == 0)
                        return false;
                return true;
            },
            "a continuation racing the stop was dropped; its awaiter is pending forever"
        );

        var doubled = 0;
        foreach (var probe in probes)
            if (probe.Ran > 1)
                doubled++;

        Expect(doubled == 0, $"{doubled} continuations ran more than once");
    }

    /// <summary>An unguarded concurrent stop hands one queue to two draining threads, and unlocked gameplay corrupts; repeated, as the window is tiny.</summary>
    private static void StopRacingStopRunsWorkOnOneThread(Func<LoopHarness> newHarness) =>
        Repeat(nameof(StopRacingStopRunsWorkOnOneThread), 20, newHarness, RaceTwoStops);

    private static void RaceTwoStops(LoopHarness harness)
    {
        const int Queued = 200;

        var probe = new LoopOverlapProbe();
        for (var i = 0; i < Queued; i++)
            harness.Loop.Post(LoopOverlapProbe.Callback, probe, in Label);

        var start = new ManualResetEventSlim();

        var stopping = new Task[2];
        for (var i = 0; i < stopping.Length; i++)
            stopping[i] = OnItsOwnThread(() =>
            {
                start.Wait();
                harness.Stop();
            });

        start.Set();

        Expect(Task.WaitAll(stopping, SettleTimeout), "two racing stops did not both return");

        WaitUntil(
            () => probe.Ran >= Queued,
            "work queued before two racing stops was dropped; its awaiter is pending forever"
        );
        Expect(probe.Ran == Queued, $"{probe.Ran - Queued} continuations ran more than once");
        Expect(
            !probe.Overlapped,
            "two racing stops drained the same loop side by side; gameplay is unlocked"
        );
    }

    private static void Run(string name, Func<LoopHarness> newHarness, Action<LoopHarness> test)
    {
        using var harness = newHarness();

        try
        {
            test(harness);
        }
        catch (LoopContractException e)
        {
            throw new LoopContractException($"{harness.Loop.Name} fails {name}: {e.Message}");
        }
    }

    private static void Repeat(
        string name,
        int rounds,
        Func<LoopHarness> newHarness,
        Action<LoopHarness> body
    )
    {
        for (var round = 0; round < rounds; round++)
        {
            using var harness = newHarness();

            try
            {
                body(harness);
            }
            catch (LoopContractException e)
            {
                throw new LoopContractException(
                    $"{harness.Loop.Name} fails {name} on round {round + 1} of {rounds}: {e.Message}"
                );
            }
        }
    }

    /// <summary>Off the pool, so a pool starved by the rest of the suite never puts its dispatch delay inside a timed window.</summary>
    private static Task OnItsOwnThread(Action body) =>
        Task.Factory.StartNew(
            body,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );

    private static void WaitUntil(Func<bool> condition, string violation)
    {
        var started = Stopwatch.GetTimestamp();
        var spin = new SpinWait();

        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(started) > SettleTimeout)
                throw new LoopContractException(violation);

            spin.SpinOnce();
        }
    }

    private static void Expect(bool held, string violation)
    {
        if (!held)
            throw new LoopContractException(violation);
    }
}
