// Copyright 2027 Finish Once contributors. MIT license.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public sealed class FinishOnce
{
    private readonly object gate = new();
    private readonly Dictionary<(string Group, string Item), bool> seen = new();
    private readonly Dictionary<string, int> pending = new(StringComparer.Ordinal);
    private readonly Func<string, Task> onGroup;
    private readonly Func<Task> onRun;
    private readonly TaskCompletionSource<bool> done =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Exception> faults = new();
    private int openGroups;
    private int skippedCount;
    private int acceptedCount;

    public FinishOnce(IEnumerable<(string Group, string Item)> plan,
                      Func<string, Task> onGroup, Func<Task> onRun)
    {
        ArgumentNullException.ThrowIfNull(plan);
        this.onGroup = onGroup ?? throw new ArgumentNullException(nameof(onGroup));
        this.onRun = onRun ?? throw new ArgumentNullException(nameof(onRun));
        foreach (var pair in plan)
        {
            if (string.IsNullOrWhiteSpace(pair.Group) || string.IsNullOrWhiteSpace(pair.Item) ||
                !seen.TryAdd(pair, false))
                throw new ArgumentException("Expected unique, nonblank group/item pairs.", nameof(plan));
            pending.TryGetValue(pair.Group, out int count);
            pending[pair.Group] = count + 1;
        }
        openGroups = pending.Count;
        if (openGroups == 0) throw new ArgumentException("Empty plan.", nameof(plan));
    }

    public Task Completion => done.Task;
    public int SkippedCount { get { lock (gate) return skippedCount; } }
    public int AcceptedCount { get { lock (gate) return acceptedCount; } }

    public async Task<bool> CompleteAsync(string group, string item, bool skipped = false)
    {
        var key = (group, item);
        lock (gate)
        {
            if (!seen.TryGetValue(key, out bool arrived))
                throw new KeyNotFoundException("Unknown group/item pair.");
            if (arrived) return false;
            seen[key] = true;
            acceptedCount++;
            if (skipped) skippedCount++;
            if (--pending[group] != 0) return true;
        }

        // User code runs outside the lock. A group remains open across its await.
        try { await onGroup(group).ConfigureAwait(false); }
        catch (Exception e) { lock (gate) faults.Add(e); }

        lock (gate)
        {
            if (--openGroups != 0) return true;
        }

        // Only the transition to zero owns this callback and the completed fault list.
        try { await onRun().ConfigureAwait(false); }
        catch (Exception e) { faults.Add(e); }

        if (faults.Count == 0) done.SetResult(true);
        else done.SetException(new AggregateException(faults));
        return true;
    }
}
