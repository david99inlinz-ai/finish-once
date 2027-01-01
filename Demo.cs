using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class FinishDemo
{
    public static async Task<string> Run(int rounds)
    {
        if (rounds < 1 || rounds > 10000) throw new ArgumentOutOfRangeException(nameof(rounds));
        var plan = new[] { ("red","a"), ("red","b"), ("blue","a"), ("blue","b") };
        int accepted = 0, skipped = 0, duplicates = 0, groupCount = 0, runCount = 0;
        for (int r=0; r<rounds; r++)
        {
            var groups = new ConcurrentDictionary<string, int>();
            int finished = 0;
            var batch = new FinishOnce(plan, async group =>
            {
                await Task.Yield();
                groups.AddOrUpdate(group, 1, (_, n) => n + 1);
            }, () =>
            {
                if (groups.Count != 2 || groups.Values.Any(count => count != 1))
                    throw new InvalidOperationException("Missing group or duplicate group callback.");
                Interlocked.Increment(ref finished);
                return Task.CompletedTask;
            });
            var writes = plan.Concat(plan.Reverse()).Select(pair => Task.Run(() =>
                batch.CompleteAsync(pair.Item1, pair.Item2, skipped: pair.Item2 == "b")));
            var receipts = await Task.WhenAll(writes).WaitAsync(TimeSpan.FromSeconds(10));
            await batch.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            if (receipts.Count(x => x) != 4 || batch.SkippedCount != 2 ||
                batch.AcceptedCount != 4 || finished != 1)
                throw new InvalidOperationException("Wrong number of completions.");
            accepted += batch.AcceptedCount;
            skipped += batch.SkippedCount;
            duplicates += receipts.Count(x => !x);
            groupCount += groups.Count;
            runCount += finished;
        }
        return $"rounds={rounds} accepted={accepted} skipped={skipped} duplicates={duplicates} group_callbacks={groupCount} run_callbacks={runCount}";
    }
}
