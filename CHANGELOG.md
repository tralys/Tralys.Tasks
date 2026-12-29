# Changelog

All notable changes to this project are documented here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.2.0] - 2026-12-29

### Added

- `Blocking`: waits for a task by blocking the thread, and refuses to on a loop, which it would deadlock.
- `ChannelWorkers<T>`: a bounded queue drained by workers a pump host runs, for work that blocks.
- `LoopSlots`: so many operations of a loop at once, with the others waiting their turn.
- `TralysLoopThread`: a project that sets it is held to pooled `async ValueTask` methods (TTSK0001, TTSK0002), which
  `[NotPooled]` excuses one from, and is given a list of banned calls that block a loop or leave it.
- `SteppedClock` and `SteppedHost`, in `Tralys.Tasks.Testing`: a clock that moves only when told, and a host that steps it
  together with every pump.
- `AwaitLabelFields`, in `Tralys.Tasks.Testing`: finds await labels that share a name, are malformed or are too many.
- `OnAnyThread` for `await foreach` and `await using`.

### Changed

- `PeriodicPump` refuses an interval longer than a timer can wait, some 49 days, where a threaded host ended it at its
  first wait.

### Fixed

- `PeriodicPump` on a threaded host no longer passes too often when its interval has a fraction of a millisecond: it waits
  whole milliseconds, rounded up.

## [0.1.0] - 2026-12-25

### Added

- `ILoop` and its synchronization context: an await resumes on the loop that started it.
- `PromiseSource<T>` and `PooledPromise<TSelf, T>`: pooled promises awaited once.
- `TaskForget`, `AsyncFaults`, `Guard` and `LoopScope`: what happens to work nobody awaits, or whose subject has gone.
- `AwaitLabel`: names an await for a loop's metrics.
- `IPumpHost`, `ThreadedPumpHost`, `PolledPumpHost`, `PeriodicPump` and `PumpJobs`: background work a test can step.
- `Tralys.Tasks.Testing`: the contract every loop has to honor, a loop that runs only when pumped, and a stepped host.
