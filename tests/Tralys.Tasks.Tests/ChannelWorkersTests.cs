using Tralys.Tasks.Testing;
using TUnit.Assertions.Enums;

namespace Tralys.Tasks.Tests;

public class ChannelWorkersTests
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Test]
    public async Task A_drain_that_outruns_its_join_releases_what_the_workers_left_queued()
    {
        using var handling = new ManualResetEventSlim();
        using var unblock = new ManualResetEventSlim();
        var workers = new ChannelWorkers<int>(
            1,
            static _ => "ChannelWorkersTests",
            8,
            item =>
            {
                if (item != 1)
                    return;

                handling.Set();
                unblock.Wait(TimeSpan.FromSeconds(10));
            }
        );
        workers.Start(new ThreadedPumpHost());
        workers.TryWrite(1);
        await Assert.That(handling.Wait(TimeSpan.FromSeconds(5))).IsTrue();
        workers.TryWrite(2);
        workers.TryWrite(3);

        List<int> released = [];
        var count = workers.Drain(TimeSpan.FromMilliseconds(20), released.Add);
        unblock.Set();

        await Assert.That(released).IsEquivalentTo([2, 3], CollectionOrdering.Matching);
        await Assert.That(count).IsEqualTo(2);
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task Workers_started_after_a_stop_end_without_a_fault_and_can_be_stopped_again()
    {
        using var sink = FaultSink.Collecting();
        var workers = Workers(static _ => { });
        workers.Cancel(Limit, static _ => { });

        workers.Start(new ThreadedPumpHost());
        workers.Drain(Limit, static _ => { });

        await Assert.That(sink.Faults).IsEmpty();
    }

    [Test]
    public async Task A_cancel_that_meets_a_start_under_way_waits_for_what_it_started()
    {
        using var handling = new ManualResetEventSlim();
        using var unblock = new ManualResetEventSlim();
        var isDone = false;
        var workers = Workers(_ =>
        {
            handling.Set();
            unblock.Wait(Limit);
            Volatile.Write(ref isDone, true);
        });
        workers.TryWrite(1);
        var wasDone = Task.FromResult(false);
        var host = new Interrupted(() =>
        {
            handling.Wait(Limit);
            wasDone = Task.Run(() =>
            {
                workers.Cancel(Limit, static _ => { });
                return Volatile.Read(ref isDone);
            });
            SpinWait.SpinUntil(() => !workers.TryWrite(0), Limit);
            wasDone.Wait(TimeSpan.FromMilliseconds(50));
        });

        workers.Start(host);
        unblock.Set();

        await Assert.That(await wasDone).IsTrue();
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task A_drain_finishes_the_queue_where_only_a_step_runs_the_workers()
    {
        using var sink = FaultSink.Collecting();
        List<int> handled = [];
        List<int> released = [];
        var pumps = new SteppedPumpHost();
        var workers = Workers(
            item =>
            {
                handled.Add(item);
                if (item is 2 or 3)
                    throw new InvalidOperationException($"{item}");
            },
            count: 2
        );
        workers.Start(pumps);
        for (var item = 1; item <= 4; item++)
            workers.TryWrite(item);

        workers.Drain(Limit, released.Add);
        pumps.Step();

        await Assert.That(handled).IsEquivalentTo([1, 2, 3], CollectionOrdering.Matching);
        await Assert.That(released).IsEquivalentTo([4]);
        await Assert
            .That(sink.Faults.Select(static fault => fault.Exception.Message))
            .IsEquivalentTo(["2", "3"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_drain_that_runs_the_passes_itself_stops_once_its_time_is_up()
    {
        var workers = Workers(static _ => Thread.Sleep(10), capacity: 1_000);
        workers.Start(new PolledPumpHost());
        for (var item = 0; item < 1_000; item++)
            workers.TryWrite(item);

        var released = workers.Drain(TimeSpan.FromMilliseconds(20), static _ => { });

        await Assert.That(released).IsGreaterThan(0);
    }

    [Test]
    [NotInParallel(FaultSink.IsolationKey)]
    public async Task What_a_faulted_worker_left_is_released_and_not_handled_by_the_drain()
    {
        using var sink = FaultSink.Collecting();
        List<int> released = [];
        var workers = Workers(static _ => throw new InvalidOperationException("broken"));
        workers.TryWrite(1);
        workers.TryWrite(2);
        workers.Start(new ThreadedPumpHost());

        workers.Drain(Limit, released.Add);

        await Assert.That(released).IsEquivalentTo([2]);
        await Assert.That(sink.Faults).HasSingleItem();
    }

    [Test]
    public async Task Drained_is_told_once_for_the_queue_a_pass_emptied()
    {
        var drained = 0;
        var pumps = new SteppedPumpHost();
        var workers = new ChannelWorkers<int>(
            1,
            static _ => "drained",
            8,
            static _ => { },
            () => drained++
        );
        workers.Start(pumps);
        pumps.Step();
        workers.TryWrite(1);
        workers.TryWrite(2);

        pumps.Step();

        await Assert.That(drained).IsEqualTo(1);
    }

    static ChannelWorkers<int> Workers(Action<int> handle, int count = 1, int capacity = 8) =>
        new(count, static i => $"worker-{i}", capacity, handle);

    sealed class Interrupted(Action beforeItReturns) : IPumpHost
    {
        readonly ThreadedPumpHost _pumps = new();

        public IPumpRun Start(IParkingPump pump)
        {
            var run = _pumps.Start(pump);
            beforeItReturns();
            return run;
        }

        public IPumpRun Start(IAwaitingPump pump) => _pumps.Start(pump);
    }
}
