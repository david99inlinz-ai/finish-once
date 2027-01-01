param([string]$Mode = 'demo', [int]$Rounds = 1)
$ErrorActionPreference = 'Stop'
if ($Mode -eq 'help') {
    'Usage: pwsh -NoProfile -File ./run.ps1 [demo|test|help] [-Rounds 1..10000]'
    exit 0
}
if ($Mode -notin @('demo','test') -or $Rounds -lt 1 -or $Rounds -gt 10000 -or $args.Count) {
    [Console]::Error.WriteLine('Use demo, test or help. Rounds must be between 1 and 10000.')
    exit 2
}
$client = if ($Mode -eq 'test') { 'CoordinatorTests.cs' } else { 'Demo.cs' }
Add-Type -Path @("$PSScriptRoot/FinishOnce.cs", "$PSScriptRoot/$client")
if ($Mode -eq 'test') {
    [CoordinatorTests]::Run().GetAwaiter().GetResult()
} else {
    [FinishDemo]::Run($Rounds).GetAwaiter().GetResult()
}
