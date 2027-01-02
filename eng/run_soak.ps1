<#
.SYNOPSIS
    Runs the side-by-side soak (plan step 5.2): every run in tests\TmDq.App.Tests\Soak\soak.json through the Avalonia
    application, each CSV export compared byte for byte with the manifest's "qt" block: v2.14.2's exported values, with
    their times on each column's sample grid (the export rounds each column's times to its sample rate since PR #380;
    every column was checked value for value against v2.14.2's own export when the blocks were re-recorded). A run
    v2.14.2 could not make (DQM/DQE, version 4.0), or whose numbers have since changed on purpose, has an "expected"
    block instead: this application's export, pinned once its values were checked (the block's "source" says how).
.DESCRIPTION
    The soak's runs read the full recordings and the local ones under tests\data, which are not committed, so its tests
    (SoakTests) are explicit: the app suite lists them and does not run them. This script runs them, one process a run
    so that each run's peak working set is its own, and prints a line a run: whether its CSV export matched the
    manifest's "qt" block (v2.14.2's values on the sample grid) or "expected" block, how long it took and the
    process's peak working set.

    Each run writes its CSV, a 1600 x 900 image of its plot (light theme) and result.json to <Out>\<run>\, for
    comparing the plots by eye. A run whose recording is missing fails; it does not skip, unless -SkipMissing is
    given: then a run whose recordings (its recording, a batch's recordings or the ones its aliases name, a stream's
    calibration recording) are not all under tests\data is listed as MISSING and left out, and the script says how
    many it left out. That is for a machine that has lost some of the uncommitted recordings: the runs it can make
    still guard what they read, and the ones it cannot are named rather than passed.

    The tmdq_core.dll the tests load is out\<Configuration>\tmdq_core.dll (TMDQ_CORE_DLL overrides), handed to the
    test exe by TMDQ_CORE_DLL: not the copy beside the exe, which the app's last build left there and a core rebuilt
    since (with -NoBuild above all) does not replace. Build it with eng\build_core_dll.ps1 first. Works under Windows
    PowerShell 5.1 and PowerShell 7.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\run_soak.ps1 [-Configuration Debug|Release] [-NoBuild]
                                                                      [-Only <run>[,<run>...]] [-Out <folder>]
                                                                      [-SkipMissing] [-Committed]

    -Committed runs the runs whose recordings are all in the repository (the manifest's "committed" key), which CI
    does on every pull request. Every one of them must be there: a missing recording fails, whatever -SkipMissing says.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild,
    [string[]]$Only,
    [string]$Out = (Join-Path ([System.IO.Path]::GetTempPath()) 'tmdq-soak'),
    [switch]$SkipMissing,
    [switch]$Committed
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$manifest = Join-Path $root 'tests\TmDq.App.Tests\Soak\soak.json'
. (Join-Path $PSScriptRoot 'common.ps1')
$exe = Get-TestExePath $root 'TmDq.App.Tests' $Configuration

# The core the runs load is the configuration's own, out\<Configuration>\tmdq_core.dll: the copy beside the test exe
# is the one its last build found, and a core rebuilt since (with -NoBuild, every time) would run as the old one.
$setDllVariable = $false
if (-not $env:TMDQ_CORE_DLL) {
    $dll = Join-Path $root "out\$Configuration\tmdq_core.dll"
    if (-not (Test-Path $dll)) {
        throw "tmdq_core.dll has not been built for $Configuration`: " +
              "run eng\build_core_dll.ps1 -Configuration $Configuration"
    }
    $env:TMDQ_CORE_DLL = $dll
    $setDllVariable = $true
}
Write-Host "Core: $env:TMDQ_CORE_DLL ($((Get-Item $env:TMDQ_CORE_DLL).LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')))"

if (-not $NoBuild) {
    # test_app.ps1 builds the app and its tests (and sets up mt.exe); -BuildOnly leaves the ordinary suite out.
    & (Join-Path $PSScriptRoot 'test_app.ps1') -Configuration $Configuration -BuildOnly
}
if (-not (Test-Path $exe)) { throw "the test executable was not produced: $exe" }

$runs = @((Get-Content $manifest -Raw | ConvertFrom-Json).runs)
if ($Committed) {
    $runs = @($runs | Where-Object { $_.committed })
    if ($runs.Count -eq 0) { throw 'no run in the manifest is marked committed' }
    $SkipMissing = $false
}
$names = @($runs | ForEach-Object { $_.name })
if ($Only) {
    $wanted = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
    $unknown = @($wanted | Where-Object { $names -notcontains $_ })
    if ($unknown.Count -gt 0) { throw "no such run in the manifest: $($unknown -join ', ')" }
    $names = @($names | Where-Object { $wanted -contains $_ })
}

# Every recording a run reads, wherever the manifest names it: "recording" (a run's, or a stream's calibration
# recording) and "recordings" (a batch's), at any depth.
function Get-RunRecording($node) {
    if ($node -is [System.Array]) { foreach ($item in $node) { Get-RunRecording $item }; return }
    if ($node -isnot [System.Management.Automation.PSCustomObject]) { return }
    foreach ($p in $node.PSObject.Properties) {
        if ($p.Name -eq 'recording' -or $p.Name -eq 'recordings') { $p.Value | ForEach-Object { "$_" } }
        else { Get-RunRecording $p.Value }
    }
}

New-Item -ItemType Directory -Force -Path $Out | Out-Null
try {
    $env:TMDQ_SOAK_OUT = $Out
    $failed = @()
    $skipped = @()
    $ErrorActionPreference = 'Continue'   # 5.1 turns native stderr into a terminating error
    foreach ($name in $names) {
        if ($SkipMissing) {
            $run = $runs | Where-Object { $_.name -eq $name } | Select-Object -First 1
            # A batch's alias names a recording under another name (SoakTests makes it as a hard link): check that one.
            $aliases = $run.aliases
            $missing = @(Get-RunRecording $run |
                ForEach-Object { if ($aliases -and $aliases.PSObject.Properties[$_]) { $aliases.$_ } else { $_ } } |
                Sort-Object -Unique |
                Where-Object { -not (Test-Path -LiteralPath (Join-Path (Join-Path $root 'tests\data') $_)) })
            if ($missing.Count -gt 0) {
                Write-Host ('{0,-32} {1}' -f $name, 'MISSING') -ForegroundColor Yellow
                $missing | ForEach-Object { Write-Host "    not on this machine: tests\data\$_" }
                $skipped += $name
                continue
            }
        }
        $env:TMDQ_SOAK_ONLY = $name
        # The run writes result.json before it compares: one left by an earlier run must not stand in for this one.
        $result = Join-Path (Join-Path $Out $name) 'result.json'
        Remove-Item $result -Force -ErrorAction SilentlyContinue
        $output = & $exe -explicit only -class TmDq.App.Tests.SoakTests 2>&1
        $code = $LASTEXITCODE
        $seconds = ''; $peak = ''
        $ran = Test-Path $result
        if ($ran) {
            $r = Get-Content $result -Raw | ConvertFrom-Json
            $seconds = '{0,7:F1} s' -f [double]$r.seconds
            $peak = '{0,7:F0} MB' -f [double]$r.peakWorkingSetMb
        }
        # Exit 0 with no result is a run that did not happen (a renamed class, a filter that matched nothing),
        # not a pass.
        if ($code -eq 0 -and -not $ran) { $code = 1 }
        $verdict = if ($code -eq 0) { 'same' } elseif (-not $ran) { 'NOT RUN' } else { 'DIFFERENT' }
        Write-Host ('{0,-32} {1,-9} {2} {3}' -f $name, $verdict, $seconds, $peak)
        if ($code -ne 0) {
            $failed += $name
            $output |
                Where-Object { "$_" -match ('\[FAIL\]|bytes, SHA-256|holds no|not on this machine|Exception|' +
                                          ', row \d+|' +
                                              'did not export what') } |
                Select-Object -First 6 | ForEach-Object { Write-Host "    $_" }
        }
    }
} finally {
    Remove-Item Env:TMDQ_SOAK_ONLY, Env:TMDQ_SOAK_OUT -ErrorAction SilentlyContinue
    if ($setDllVariable) { Remove-Item Env:TMDQ_CORE_DLL -ErrorAction SilentlyContinue }   # not the caller's session
}

Write-Host "Output: $Out"
if ($skipped.Count -gt 0) {
    Write-Warning ("$($skipped.Count) of $($names.Count) run(s) left out, their recordings missing (-SkipMissing); " +
                   "they guarded nothing: $($skipped -join ', ')")
}
$ranCount = $names.Count - $skipped.Count
# Every run left out is a soak that checked nothing, which must not read as a pass.
if ($ranCount -eq 0) { throw "no run was made: every run's recordings are missing (-SkipMissing)" }
if ($failed.Count -gt 0) {
    throw "$($failed.Count) of $ranCount run(s) did not export the manifest's qt or expected block " +
          "(v2.14.2's values on the sample grid, or a version 4.0 mode's pinned export): $($failed -join ', ')"
}
Write-Host ("All $ranCount run(s) that were made exported the manifest's qt or expected block (v2.14.2's values " +
            "on the sample grid, or an export pinned since).")
