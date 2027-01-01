# Two workers, one final callback

This experiment follows [the original report](https://github.com/microsoft/testfx/issues/13283)
and the [discussion of competing class completions](https://github.com/microsoft/testfx/issues/13283#issuecomment-8276246216).
It uses the following files at commit `afd105b376e47aab7d0f813f5d6a3f94a5439cf7`:

- [ClassCleanupManager.cs](https://github.com/microsoft/testfx/blob/afd105b376e47aab7d0f813f5d6a3f94a5439cf7/src/MSTest/MSTestAdapter.PlatformServices/Execution/ClassCleanupManager.cs#L12-L54)
- [UnitTestRunner.TestFilter.cs](https://github.com/microsoft/testfx/blob/afd105b376e47aab7d0f813f5d6a3f94a5439cf7/src/MSTest/MSTestAdapter.PlatformServices/Execution/UnitTestRunner.TestFilter.cs#L163-L216)
- [UnitTestRunner.RunSingleTest.cs](https://github.com/microsoft/testfx/blob/afd105b376e47aab7d0f813f5d6a3f94a5439cf7/src/MSTest/MSTestAdapter.PlatformServices/Execution/UnitTestRunner.RunSingleTest.cs#L340-L378)

The original last-class check reads whether a dictionary is empty.
If two workers reach that read after both have removed their classes, both
can take the cleanup branch. A delayed filtered worker can even take it
without being the last test in its class.

## What was measured

The harness compiles the exact class countdown and completion methods
and the two original conditional expressions. A two-party barrier holds
both threads after bookkeeping and before the conditions. For the same-class
case an extra rendezvous orders the filtered notification first. A counter
replaces the callback. Results below count **decisions to invoke cleanup**
under that forced schedule. They are not an estimate of how often a real
test suite hits the race.

| Schedule | Batches | Original decisions per batch | After patch |
| --- | ---: | ---: | ---: |
| One class, delayed filtered worker | 500 | 2 | 1 |
| Two classes, both run normally | 500 | 2 | 1 |
| Two classes, one filtered | 500 | 2 | 1 |
| Two classes, both finish via filtered paths | 500 | 2 | 1 |
| Assembly initialization absent, all four schedules | 100 | 0 | 0 |

The patch preserves the read-only emptiness property and adds a locked,
one-winner claim. Both paths check eligibility first. No callback executes
inside this lock. The isolated harness uses stub test records and a synthetic
initialization flag. It omits the test scheduler, actual cleanup methods,
exception reporting, retries, and the separate force-cleanup path. It does not
demonstrate a full TestFX integration or claim an upstream merge.

## Offline replay

Use a disposable directory containing the three linked files at their
original relative paths under `src/MSTest/MSTestAdapter.PlatformServices/Execution/`. Preserve the original
bytes, including BOM and LF endings. The script checks all three SHA-256
values before compiling a selected excerpt. Mixed or unknown revisions fail.

```powershell
$tree = 'path/to/disposable-tree'
$patch = (Resolve-Path ./finish-once.patch).Path
pwsh -NoProfile -File ./replay.ps1 -Tree $tree
if ($LASTEXITCODE) { throw 'Baseline failed' }
git -C $tree -c core.autocrlf=false apply --check $patch
if ($LASTEXITCODE) { throw 'Patch does not match' }
git -C $tree -c core.autocrlf=false apply $patch
if ($LASTEXITCODE) { throw 'Could not apply patch' }
try {
    pwsh -NoProfile -File ./replay.ps1 -Tree $tree
    if ($LASTEXITCODE) { throw 'Patched check failed' }
} finally {
    git -C $tree -c core.autocrlf=false apply --reverse $patch
    if ($LASTEXITCODE) { throw 'Could not restore original files' }
}
pwsh -NoProfile -File ./replay.ps1 -Tree $tree
```

Read each histogram as the number of batches with zero, one or two decisions.
The independent demo and tests need none of these upstream files.
