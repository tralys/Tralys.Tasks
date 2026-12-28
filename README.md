# Tralys.Tasks

Async for a .NET program built around one loop: a game's frame, a server's tick, a UI thread. An `await` comes back to
the loop it started on, whichever thread finishes the work, and promises are pooled so that the await allocates next to
nothing. `Tralys.Tasks` itself is trim- and NativeAOT-compatible.

Targets `net11.0`. The package is new, and its API may change before 1.0.

## Install

```sh
dotnet add package Tralys.Tasks
dotnet add package Tralys.Tasks.Testing # in the test project
```

## Await

```csharp
static readonly AwaitLabel Price = AwaitLabel.Create("Shop.Price");

async ValueTask Buy(Player player)
{
    var promise = PromiseSource<int>.Rent(Price);
    socket.Send(request, onReply: price => promise.TrySetResult(price)); // on any thread

    var price = await promise.TakeTask().While(player); // back on the loop
    player.Pay(price);

    await loop.Delay(TimeSpan.FromSeconds(5));
}

Buy(player).Forget();
```

- A promise's task is awaited once. Call `.Preserve()` on it to await it again.
- The first result wins. A later one returns `false`, even when the promise has gone back to its pool.
- `While(subject)` throws `AbandonedException` at the resume if the subject, an `IAlive`, has gone. `Surviving(subject)`
  hands back the result and whether the subject is alive.
- An await that began on a loop and lands after that loop has stopped throws `AbandonedException` in place of its result,
  so the code after it never runs off the loop. A fault still arrives as itself, and a plain `Task` carries on as usual.
- A result that has to be released, such as a lease, is awaited with `Surviving` on the promise's own task: that hands it
  back even after the stop.
- An await of a promise that began on no loop resumes on the thread that settles it, even when that is a loop's.
- `Delay` runs on the loop's clock and is called on the loop's thread. Stopping the loop cancels it. A delay of zero or
  less, `Timeout.InfiniteTimeSpan` included, completes at once.
- `loop.SwitchTo()` moves a method onto a loop. `.OnAnyThread()` on a task skips the way back, as it does on what an
  `await foreach` or an `await using` awaits.
- `Forget` observes a task nobody awaits. Its exception goes to the sink given to `AsyncFaults.Install`; without one, to
  stderr, and a debug build of the application ends. Cancellations and abandoned awaits are only counted.
- An `AwaitLabel` names an await for the loop's metrics. A process keeps 192; any more count as `Overflow`.
- `Blocking.Run(task)` waits on a thread that is no loop's, and throws on one that is, where it would deadlock.
- `LoopSlots` lets so many operations of a loop run at once. One that gives its slot back for a while takes a slot again
  ahead of newcomers.

## Bring a loop

The loop is yours: implement `ILoop`, and run what is posted to it in order, one at a time, with its `Context` installed.
A post is never dropped, so what arrives after the loop has stopped runs on the thread pool.
[`GameLoop`](https://github.com/tralys/Tralys.Tasks/blob/master/samples/GameLoop.cs) is one to start from: a game calls
its `RunFrame` once a frame. `Tralys.Tasks.Testing` checks yours:

```csharp
LoopContract.Verify(() => new MyLoopHarness()); // a LoopHarness pumps, stops and advances your loop
```

## Background work

A pump is a background loop's body, run one pass at a time by an `IPumpHost`. Code that takes the host as an argument
runs on real threads in production and on the test's own thread in a test.

```csharp
IPumpHost pumps = new ThreadedPumpHost();

var heartbeat = new PeriodicPump("heartbeat", TimeSpan.FromSeconds(1), TimeProvider.System, SendHeartbeat);
heartbeat.Start(pumps);

var map = await pumps.Run("load-map", LoadMap); // once, off the loop

heartbeat.Stop(TimeSpan.FromSeconds(5)); // waits up to 5 seconds for a pass under way
```

| Host | Where a pump runs |
|---|---|
| `ThreadedPumpHost` | A thread or a thread-pool loop of its own |
| `PolledPumpHost` | The thread that calls `Poll`, one pass a call |
| `SteppedPumpHost`, in `Testing` | The thread that calls `Step`, until no pump has work left |

`ChannelWorkers<T>` hands blocking work to threads of its own through a bounded queue, which refuses what it has no room
for:

```csharp
var saves = new ChannelWorkers<Save>(workerCount: 2, i => $"save-{i}", capacity: 256, Write);
saves.Start(pumps);

if (!saves.TryWrite(save))
    Log("the disk is behind");

saves.Drain(TimeSpan.FromSeconds(5), lost => Log($"{lost} was not written"));
```

What escapes a `PeriodicPump`'s pass ends the pump, and goes to the sink of `AsyncFaults` unless its `faulted` callback
or its host hears it.

## Test

`SteppedHost` steps a clock and every pump timed by it, so a test waits in simulated time and a hang fails at once:

```csharp
var host = new SteppedHost(frameLength: TimeSpan.FromMilliseconds(50));
var heartbeat = new PeriodicPump("heartbeat", TimeSpan.FromSeconds(1), host.Clock, SendHeartbeat);
heartbeat.Start(host.Pumps);

host.Until(() => sent == 3); // 60 steps, and no real time
```

`Testing` also has `FakeLoop`, which runs only when pumped and keeps its own clock, `FaultSink`, which collects what
reaches `AsyncFaults`, and `AwaitLabelFields`, which finds labels that share a name or are too many.

## Hold a project to its loop

```xml
<PropertyGroup>
  <TralysLoopThread>true</TralysLoopThread>
</PropertyGroup>
```

| Rule | Reports |
|---|---|
| TTSK0001 | An `async ValueTask` method that neither uses `PoolingAsyncValueTaskMethodBuilder` nor is marked `[NotPooled]` |
| TTSK0002 | A lambda like that |
| RS0030 | A call that blocks a loop or leaves it, such as `Task.Wait`, `Task.Result` or `ConfigureAwait`, and what to call instead |

RS0030 comes from `Microsoft.CodeAnalysis.BannedApiAnalyzers`, which the project has to reference itself. A call that
your own `BannedSymbols.txt` bans too is reported as RS0031 until you take it out of yours.

## Allocation profile

Measured once warm, on x64. What your loop's queue and timers allocate is extra.

| Scope | Allocation |
|---|---|
| Await settled on its loop, `SwitchTo` or `Delay` | 0 B |
| Await settled on another thread | 0 B, or 32 B if it settles just as the await begins |
| `Task` awaited on a loop and finished elsewhere | Up to 32 B for the way back |
| `OnAnyThread`, settled on another thread | Up to 140 B |
| `Forget`, settled on another thread | Up to 280 B |
| Each promise pending beyond what the pool keeps | About 140 B |
| Async method that suspends | Its state machine, unless it uses `PoolingAsyncValueTaskMethodBuilder` |
| `Post` or `SwitchTo` on a `ThreadedPumpHost` | About 350 B, and 500 B for `Run` |

A pool keeps one item per thread and one per core, and an item goes back to the pool of the thread that finishes with it.
So `OnAnyThread` and `Forget` miss the pool when another thread settles them.

## Building

```sh
dotnet build Tralys.Tasks.slnx
dotnet run --project tests/Tralys.Tasks.Tests --no-build
```

## License

MIT.
