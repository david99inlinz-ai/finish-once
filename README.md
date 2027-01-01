# Finish Once

Coordinate a fixed batch of concurrent .NET jobs. A skipped job counts toward
its group. A repeated report does not. Each group runs its own asynchronous
finalizer once, and one batch callback runs after **all** group callbacks finish.

For example, a test runner can flush each suite's in-memory results, then
publish its overall summary once. A job that finishes late cannot publish a
second copy by observing that every group is already empty.

## Run a local example

Tested with PowerShell 7.6.9 and .NET 10. Use a fresh process for each command.
The demo only increments in-memory counters. No project restore is needed.

```powershell
pwsh -NoProfile -File ./run.ps1 demo -Rounds 1000
pwsh -NoProfile -File ./run.ps1 test
pwsh -NoProfile -File ./run.ps1 help
```

The 1,000-round demo submits eight notifications per round for four keys.
The measured totals were 4,000 accepted (including 2,000 skipped), 4,000
duplicates ignored, 2,000 completed groups and 1,000 batch callbacks.

## Use the library

Include [FinishOnce.cs](FinishOnce.cs) in a modern .NET application.
[Demo.cs](Demo.cs) is a complete caller. A minimal example:

```csharp
var run = new FinishOnce(
    new[] { ("suite", "first"), ("suite", "second") },
    group => { Console.WriteLine("Group " + group); return Task.CompletedTask; },
    () => { Console.WriteLine("Batch finished"); return Task.CompletedTask; });

await Task.WhenAll(
    run.CompleteAsync("suite", "first"),
    run.CompleteAsync("suite", "second", skipped: true),
    run.CompleteAsync("suite", "first"));
await run.Completion;
```

Keys are case-sensitive, nonblank group/item pairs with unique entries
in the plan. The first notification for a key wins. Its task returns true.
Repeats return false even when the first callback is still running. Unknown
keys raise `KeyNotFoundException`. A group with only skipped jobs still finalizes.

- An accepted notification may run a callback. Await `Completion` to observe the
  whole batch. Group callbacks can overlap. User code runs outside the state lock.
- A callback failure does not reopen a job or retry side effects. The batch
  callback still runs after every group has settled. Awaiting `Completion`
  reports collected errors as an `AggregateException`.
- Missing notifications or callbacks that never return keep the batch open.
  Use a caller-side timeout such as `Completion.WaitAsync(timeout)`. A timeout
  does not cancel a running callback. Avoid waiting on the same batch from
  inside a callback.
- The guarantee is per live instance, in one process. It does not cover
  restarts, distributed workers or transactional delivery to an external system.
  Discard the instance after the run. It keeps the planned keys for deduplication.

[Tests](CoordinatorTests.cs) include concurrent duplicates, skipped jobs,
out-of-order completions, asynchronous callbacks, fault aggregation and
independent batches.

## Origin

[Microsoft TestFX #13283](https://github.com/microsoft/testfx/issues/13283)
describes a repeated assembly cleanup. The standalone library uses a
countdown of **finished callbacks**. The optional [upstream patch](finish-once.patch)
uses a single locked claim at the two tested decision sites.
See [the isolated replay](REPLAY.md) for its scope, controls and measurements.

[MIT license](LICENSE) · [Attribution](NOTICE)
