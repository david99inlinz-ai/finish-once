using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class CoordinatorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static TaskCompletionSource<bool> Signal() =>
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static void RejectPlan((string Group, string Item)[] plan)
    {
        try
        {
            _ = new FinishOnce(plan, group => Task.CompletedTask, () => Task.CompletedTask);
        }
        catch (ArgumentException)
        {
            return;
        }
        throw new InvalidOperationException("invalid plan accepted");
    }

    private static Task InvalidPlans()
    {
        RejectPlan(Array.Empty<(string, string)>());
        RejectPlan(new[] { ("a", "one"), ("b", "two"), ("a", "one") });
        return Task.CompletedTask;
    }

    private static async Task UnknownKeys()
    {
        var batch = new FinishOnce(new[] { ("a", "one"), ("b", "two") },
            group => Task.CompletedTask, () => Task.CompletedTask);
        foreach (var key in new[] { ("a", "two"), ("c", "one") })
        {
            try
            {
                await batch.CompleteAsync(key.Item1, key.Item2).ConfigureAwait(false);
            }
            catch (KeyNotFoundException)
            {
                continue;
            }
            throw new InvalidOperationException("unknown key accepted");
        }
        Require(!batch.Completion.IsCompleted, "unknown key completed batch");
        var results = await Task.WhenAll(batch.CompleteAsync("a", "one"),
            batch.CompleteAsync("b", "two")).ConfigureAwait(false);
        Require(results.All(result => result), "unknown key consumed a valid item");
        await batch.Completion.ConfigureAwait(false);
    }

    private static async Task SkippedItems()
    {
        int groups = 0, runs = 0;
        var batch = new FinishOnce(new[] { ("a", "one"), ("a", "two") },
            group => { Interlocked.Increment(ref groups); return Task.CompletedTask; },
            () => { Interlocked.Increment(ref runs); return Task.CompletedTask; });
        var first = batch.CompleteAsync("a", "two", skipped: true);
        Require(Volatile.Read(ref groups) == 0 && !batch.Completion.IsCompleted,
            "one skipped item finished an incomplete group");
        var second = batch.CompleteAsync("a", "one", skipped: true);
        Require((await Task.WhenAll(first, second).ConfigureAwait(false)).All(result => result),
            "skipped item was not counted");
        await batch.Completion.ConfigureAwait(false);
        Require(!await batch.CompleteAsync("a", "two").ConfigureAwait(false),
            "duplicate after skip was counted");
        Require(groups == 1 && runs == 1, "all-skipped callbacks");
    }

    private static async Task ConcurrentNotifications()
    {
        (string Group, string Item)[] plan = {
            ("alpha", "shared"), ("alpha", "last"), ("beta", "first"),
            ("beta", "shared"), ("gamma", "single")
        };
        var counts = new ConcurrentDictionary<string, int>();
        int runs = 0;
        var batch = new FinishOnce(plan,
            group => { counts.AddOrUpdate(group, 1, (key, old) => old + 1); return Task.CompletedTask; },
            () => { Interlocked.Increment(ref runs); return Task.CompletedTask; });
        var start = Signal();
        var tasks = Enumerable.Range(0, plan.Length * 12).Select(index => Task.Run(async () =>
        {
            var key = plan[(index * 3 + 1) % plan.Length];
            await start.Task.ConfigureAwait(false);
            bool accepted = await batch.CompleteAsync(key.Group, key.Item, index % 2 == 0)
                .ConfigureAwait(false);
            return (Key: key, Accepted: accepted);
        })).ToArray();
        start.SetResult(true);
        var receipts = await Task.WhenAll(tasks).ConfigureAwait(false);
        await batch.Completion.ConfigureAwait(false);
        foreach (var key in plan)
        {
            var matching = receipts.Where(receipt => receipt.Key == key).ToArray();
            Require(matching.Length == 12 && matching.Count(receipt => receipt.Accepted) == 1,
                "incorrect number of accepted concurrent notifications");
        }
        Require(counts.Count == 3 && new[] { "alpha", "beta", "gamma" }.All(group =>
            counts.TryGetValue(group, out int number) && number == 1) && runs == 1,
            "concurrent callback counts");
    }

    private static async Task WaitsForCallbacks()
    {
        var groupEntered = Signal();
        var allowGroup = Signal();
        var runEntered = Signal();
        var allowRun = Signal();
        int finishedGroups = 0, runs = 0;
        var batch = new FinishOnce(new[] { ("held", "one"), ("other", "two") },
            async group =>
            {
                if (group == "held")
                {
                    groupEntered.TrySetResult(true);
                    await allowGroup.Task.ConfigureAwait(false);
                }
                Interlocked.Increment(ref finishedGroups);
            },
            async () =>
            {
                Require(Volatile.Read(ref finishedGroups) == 2, "run started before groups finished");
                Interlocked.Increment(ref runs);
                runEntered.TrySetResult(true);
                await allowRun.Task.ConfigureAwait(false);
            });
        var held = Task.Run(() => batch.CompleteAsync("held", "one"));
        var other = Task.Run(() => batch.CompleteAsync("other", "two"));
        try
        {
            await groupEntered.Task.WaitAsync(Timeout).ConfigureAwait(false);
            Require(!runEntered.Task.IsCompleted && !batch.Completion.IsCompleted,
                "held group did not hold the run open");
            allowGroup.SetResult(true);
            await runEntered.Task.WaitAsync(Timeout).ConfigureAwait(false);
            Require(!batch.Completion.IsCompleted, "completion did not wait for the run callback");
        }
        finally
        {
            allowGroup.TrySetResult(true);
            allowRun.TrySetResult(true);
        }
        Require((await Task.WhenAll(held, other).ConfigureAwait(false)).All(result => result),
            "held callbacks lost a receipt");
        await batch.Completion.ConfigureAwait(false);
        Require(runs == 1 && finishedGroups == 2, "held callback counts");
    }

    private static async Task AggregatesFailures()
    {
        int groups = 0, runs = 0;
        var batch = new FinishOnce(new[] { ("a", "one"), ("b", "two") },
            group =>
            {
                Interlocked.Increment(ref groups);
                if (group == "a") throw new InvalidOperationException("group-a");
                return Task.FromException(new InvalidOperationException("group-b"));
            },
            () =>
            {
                Interlocked.Increment(ref runs);
                return Task.FromException(new InvalidOperationException("run"));
            });
        var receipts = await Task.WhenAll(batch.CompleteAsync("a", "one"),
            batch.CompleteAsync("b", "two")).ConfigureAwait(false);
        Require(receipts.All(result => result), "callback failure lost an accepted receipt");
        try
        {
            await batch.Completion.ConfigureAwait(false);
        }
        catch (AggregateException error)
        {
            var messages = error.Flatten().InnerExceptions.Select(item => item.GetBaseException().Message)
                .OrderBy(message => message, StringComparer.Ordinal);
            Require(messages.SequenceEqual(new[] { "group-a", "group-b", "run" }), "lost callback failure");
            Require(groups == 2 && runs == 1, "callback count after failures");
            Require(!await batch.CompleteAsync("a", "one", skipped: true).ConfigureAwait(false),
                "failed callbacks reopened completed item");
            return;
        }
        throw new InvalidOperationException("completion did not report callback failures");
    }

    private static async Task IndependentBatches()
    {
        int runsA = 0, runsB = 0;
        var plan = new[] { ("same", "key") };
        var a = new FinishOnce(plan, group => Task.CompletedTask,
            () => { Interlocked.Increment(ref runsA); return Task.CompletedTask; });
        var b = new FinishOnce(plan, group => Task.CompletedTask,
            () => { Interlocked.Increment(ref runsB); return Task.CompletedTask; });
        Require(await b.CompleteAsync("same", "key").ConfigureAwait(false), "batch B receipt");
        await b.Completion.ConfigureAwait(false);
        Require(!a.Completion.IsCompleted && runsA == 0 && runsB == 1, "batches shared state");
        Require(await a.CompleteAsync("same", "key").ConfigureAwait(false), "batch A receipt");
        await a.Completion.ConfigureAwait(false);
        Require(runsA == 1 && runsB == 1, "independent run counts");
    }

    public static async Task<string> Run()
    {
        Func<Task>[] cases = { InvalidPlans, UnknownKeys, SkippedItems, ConcurrentNotifications,
            WaitsForCallbacks, AggregatesFailures, IndependentBatches };
        int passed = 0;
        foreach (var check in cases)
        {
            await Task.Run(check).WaitAsync(Timeout).ConfigureAwait(false);
            passed++;
        }
        return $"{passed} passed";
    }
}
