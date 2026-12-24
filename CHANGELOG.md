# Changelog

All notable changes to this project are documented here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.1.0] - 2026-12-25

### Added

- `ILoop` and its synchronization context: an await resumes on the loop that started it.
- `PromiseSource<T>` and `PooledPromise<TSelf, T>`: pooled promises awaited once.
- `TaskForget`, `AsyncFaults`, `Guard` and `LoopScope`: what happens to work nobody awaits, or whose subject has gone.
- `AwaitLabel`: names an await for a loop's metrics.
- `IPumpHost`, `ThreadedPumpHost`, `PolledPumpHost`, `PeriodicPump` and `PumpJobs`: background work a test can step.
- `Tralys.Tasks.Testing`: the contract every loop has to honor, a loop that runs only when pumped, and a stepped host.
