param([Parameter(Mandatory)][string]$Tree)
$ErrorActionPreference = 'Stop'
$directory = Join-Path $Tree 'src/MSTest/MSTestAdapter.PlatformServices/Execution/'
$names = @('ClassCleanupManager.cs', 'UnitTestRunner.TestFilter.cs', 'UnitTestRunner.RunSingleTest.cs')
$original = @(
    '26b41d4d8dc17b5d7e20d8788fe3198406d67700a3bb6e6910af5553bf4800dd'
    '839dce4f39c703917634d6b970e8fd9483e8a29cc855f53157c6dd7ba2e089ee'
    '21f6aaa1380c482aa75e94e6f0f32beb85d424de13e01e78d3f3bb0ec2fae04c'
)
$updated = @(
    'a21d104538fe106759304d19a461a6908afb98ce0a013a399362a9d68ed18f29'
    '25c9eb35f8329a0b1519c6ac63795fb6aea50c5a57ced558b8658bb2da6de17d'
    'b58a3fcbd5fd400b1062976754cc3455e8af936fd8928d155e05fa2e40d77b8b'
)
$source = @{}
for ($i = 0; $i -lt $names.Count; $i++) {
    $path = Join-Path $directory $names[$i]
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $path).ProviderPath)
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    if ($i -eq 0) { $changed = $digest -eq $updated[0] }
    $required = if ($changed) { $updated[$i] } else { $original[$i] }
    if ($required -ne $digest) { throw 'Source mismatch or partial patch.' }
    $source[$i] = [Text.Encoding]::UTF8.GetString($bytes).Split([char]10)
}
$last = if ($changed) { 69 } else { 53 }
$manager = $source[0][11..$last] -join [char]10
$filtered = $source[1][215]
$normal = $source[2][375..377] -join [char]10
$code = @"
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal record TestMethod(string FullClassName);
internal record UnitTestElement(TestMethod TestMethod);
internal record TestMethodInfo(Holder Parent);
internal record Holder(AssemblyState Parent);
internal record AssemblyState(bool IsAssemblyInitializeExecuted);
internal static class AdapterApplicationStateGuard {
    public static Exception Unreachable() => new InvalidOperationException("Invalid schedule");
}
$manager
}
public static class CleanupProbe {
    static bool Eligible(ClassCleanupManager _classCleanupManager, bool isLastTestInClass,
                         bool skipped, bool initialized) {
        bool _assemblyInitializeWasExecuted = initialized;
        var testMethodInfo = new TestMethodInfo(new Holder(new AssemblyState(initialized)));
        object testContextForClassCleanup = isLastTestInClass ? new object() : null;
        if (skipped) {
            $filtered
                return true;
            return false;
        }
        $normal
            return true;
        return false;
    }

    public static int[] Race(int kind, bool initialized, int rounds) {
        // 0: same class, filtered worker first. 1: distinct runnable classes.
        // 2: distinct mixed classes. 3: distinct filtered classes.
        var a = new TestMethod("A");
        var b = new TestMethod(kind == 0 ? "A" : "B");
        var plan = new[] { new UnitTestElement(a), new UnitTestElement(b) };
        var runs = Enumerable.Range(0, rounds).Select(_ => new ClassCleanupManager(plan)).ToArray();
        var counts = new int[rounds];
        using var step = new Barrier(2);
        void Meet() {
            if (!step.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }
        void Worker(int id) {
            TestMethod method = id == 0 ? a : b;
            for (int i=0; i<rounds; ++i) {
                var run = runs[i];
                if (kind == 0 && id == 1) Meet();
                run.MarkTestComplete(method, out bool last);
                if (kind == 0 && id == 0) Meet();
                if (last) run.MarkClassComplete(method.FullClassName);
                // Hold both workers between bookkeeping and the original guard.
                Meet();
                bool skipped = kind == 3 || (kind != 1 && id == 0);
                if (Eligible(run, last, skipped, initialized)) Interlocked.Increment(ref counts[i]);
            }
        }
        Task Start(int id) => Task.Factory.StartNew(() => Worker(id), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task.WaitAll(Start(0), Start(1));
        return new[] {counts.Count(x=>x==0), counts.Count(x=>x==1), counts.Count(x=>x==2)};
    }
}
"@
Add-Type -TypeDefinition $code
$cases = @('filtered-first','normal-normal','mixed','filtered-filtered')
foreach ($kind in 0..3) {
    foreach ($active in @($true,$false)) {
        $rounds = if ($active) { 500 } else { 25 }
        $expected = if (!$active) { 0 } elseif ($changed) { 1 } else { 2 }
        $histogram = [CleanupProbe]::Race($kind, $active, $rounds)
        if ($histogram[$expected] -ne $rounds) { throw "Unexpected counts: $histogram" }
        Write-Output "$($cases[$kind]) initialized=$active patched=$changed [zero,one,two]=$histogram"
    }
}
