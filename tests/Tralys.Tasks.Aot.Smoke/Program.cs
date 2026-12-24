using Tralys.Tasks;
using Tralys.Tasks.Testing;

var limit = TimeSpan.FromSeconds(30);
var failures = new List<string>();
using var sink = FaultSink.Collecting();

var loop = new FakeLoop();
var pumps = new ThreadedPumpHost();
var subject = new Subject();
var promise = PromiseSource<int>.Rent(AwaitLabel.Create("Smoke.Reply"));
var log = new List<string>();

using (loop.EnterLoop())
    Play().Forget();

var settled = pumps.Post("settle", () => promise.TrySetResult(7));
Check(settled.Join(limit), "a job on a threaded host ends");
Check(log.Count == 0, "a reply from another thread waits for the loop");
loop.Pump();
loop.Advance(TimeSpan.FromSeconds(1));
loop.Pump();
Check(string.Join(' ', log) == "7 delayed", "an await and a delay land on the loop, in order");
Check(
    SpinWait.SpinUntil(() => sink.Faults.Count == 1, limit),
    "what a forgotten method throws reaches the sink"
);

using var passed = new ManualResetEventSlim();
var pump = new PeriodicPump("smoke", TimeSpan.FromMilliseconds(1), TimeProvider.System, passed.Set);
pump.Start(pumps);
Check(passed.Wait(limit), "a periodic pump passes on the thread pool");
Check(pump.Stop(limit), "a stopped pump ends");
Check(await pumps.Run("job", () => 8) == 8, "a job hands back what it returns");

foreach (var failure in failures)
    Console.Error.WriteLine($"FAILED: {failure}");
if (failures.Count > 0)
    return 1;

Console.WriteLine("Tralys.Tasks AOT smoke passed.");
return 0;

void Check(bool condition, string what)
{
    if (!condition)
        failures.Add(what);
}

async ValueTask Play()
{
    log.Add($"{await promise.TakeTask().While(subject)}");
    await loop.Delay(TimeSpan.FromSeconds(1));
    log.Add("delayed");
    throw new InvalidDataException();
}

sealed class Subject : IAlive
{
    public bool IsAlive => true;
}
