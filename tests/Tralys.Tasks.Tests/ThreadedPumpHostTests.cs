using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class ThreadedPumpHostTests
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Test]
    public async Task A_parking_pump_has_one_thread_from_its_first_pass_until_it_has_been_told_of_its_end()
    {
        var pump = new Parking(parks: 3);

        var run = new ThreadedPumpHost().Start(pump);
        var isOver = run.Join(Limit);

        await Assert.That(isOver).IsTrue();
        await Assert.That(pump.Threads.Distinct()).HasSingleItem();
        await Assert.That(pump.Calls).IsEqualTo("pass park pass park pass park told");
        await Assert.That(run.ThreadId).IsEqualTo(0);
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task What_a_pump_throws_on_hearing_its_end_reaches_the_sink_from_either_loop()
    {
        using var sink = FaultSink.Collecting();
        var pumps = new ThreadedPumpHost();
        var parking = new Parking(parks: 1, () => throw new InvalidOperationException("told"));
        var awaiting = new PeriodicPump(
            "awaiting",
            TimeSpan.Zero,
            TimeProvider.System,
            () => throw new InvalidOperationException("pass"),
            _ => throw new InvalidOperationException("told")
        );

        pumps.Start(parking).Join(Limit);
        awaiting.Start(pumps);
        SpinWait.SpinUntil(() => sink.Faults.Count > 1, Limit);

        await Assert
            .That(sink.Faults.Select(static fault => (fault.Context, fault.Exception.Message)))
            .IsEquivalentTo([("parking", "told"), ("awaiting", "told")]);
    }

    [Test]
    public async Task A_loop_keeps_none_of_its_starters_async_locals_and_a_job_has_them()
    {
        var ambient = new AsyncLocal<int> { Value = 7 };
        var pumps = new ThreadedPumpHost();
        var ofLoops = new System.Collections.Concurrent.ConcurrentBag<int>();
        void Look() => ofLoops.Add(ambient.Value);

        pumps.Start(new Parking(parks: 1, Look)).Join(Limit);
        var periodic = new PeriodicPump("periodic", TimeSpan.Zero, TimeProvider.System, Look);
        periodic.Start(pumps);
        SpinWait.SpinUntil(() => ofLoops.Count > 1, Limit);
        periodic.Stop(Limit);
        var ofJob = await pumps.Run("job", () => ambient.Value);

        await Assert.That(ofLoops).All(static value => value == 0);
        await Assert.That(ofLoops.Count).IsGreaterThan(1);
        await Assert.That(ofJob).IsEqualTo(7);
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task Async_work_is_over_when_its_task_is_and_its_late_fault_reaches_the_sink()
    {
        using var sink = FaultSink.Collecting();
        var pumps = new ThreadedPumpHost();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pumps.Post(
            "posted",
            async () =>
            {
                await gate.Task;
                throw new InvalidOperationException("late");
            }
        );
        var empty = pumps.Run("empty", async () => await gate.Task);
        var valued = pumps.Run(
            "valued",
            async () =>
            {
                await gate.Task;
                return 7;
            }
        );
        var emptyValueTask = pumps.Run("empty", async ValueTask () => await gate.Task);
        var valuedValueTask = pumps.Run(
            "valued",
            async ValueTask<int> () =>
            {
                await gate.Task;
                return 8;
            }
        );
        await Task.Delay(50);
        var wasEarly =
            empty.IsCompleted
            || valued.IsCompleted
            || emptyValueTask.IsCompleted
            || valuedValueTask.IsCompleted;

        gate.SetResult();
        await empty;
        await emptyValueTask;
        var value = await valued;
        var valueOfValueTask = await valuedValueTask;
        SpinWait.SpinUntil(() => sink.Faults.Count > 0, Limit);

        await Assert.That(wasEarly).IsFalse();
        await Assert.That(value).IsEqualTo(7);
        await Assert.That(valueOfValueTask).IsEqualTo(8);
        await Assert.That(sink.Faults.Single().Context).IsEqualTo("posted");
    }

    [Test]
    public async Task A_stop_from_its_own_pass_or_fault_handler_does_not_wait_for_itself()
    {
        var joined = new TaskCompletionSource<bool>();
        using var isStarted = new ManualResetEventSlim();
        PeriodicPump? pump = null;
        pump = new PeriodicPump(
            "self",
            TimeSpan.Zero,
            TimeProvider.System,
            () =>
            {
                isStarted.Wait(Limit);
                pump?.Stop(Limit);
                throw new InvalidOperationException("ended");
            },
            _ => joined.SetResult(pump?.Stop(Limit) ?? true)
        );

        pump.Start(new ThreadedPumpHost());
        isStarted.Set();
        var hasEndedEarly = await Task.WhenAny(joined.Task, Task.Delay(Limit / 2)) == joined.Task;

        await Assert.That(hasEndedEarly).IsTrue();
        await Assert.That(await joined.Task).IsFalse();
    }

    sealed class Parking(int parks, Action? told = null) : IParkingPump
    {
        readonly List<string> _calls = [];
        int _parks;

        public List<int> Threads { get; } = [];

        public string Calls => string.Join(' ', _calls);

        public string Name => "parking";

        public bool Stopped => _parks >= parks;

        public bool PumpOnce()
        {
            Note("pass");
            return false;
        }

        public bool Park()
        {
            Note("park");
            return ++_parks < parks;
        }

        public void Exited(Exception? fault)
        {
            Note(fault is null ? "told" : "faulted");
            told?.Invoke();
        }

        void Note(string call)
        {
            _calls.Add(call);
            Threads.Add(Environment.CurrentManagedThreadId);
        }
    }
}
