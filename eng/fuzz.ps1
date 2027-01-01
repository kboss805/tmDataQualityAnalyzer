<#
.SYNOPSIS
    Fuzzes the core's readers with libFuzzer under AddressSanitizer (tests\fuzz).

.DESCRIPTION
    The readers of the files a user hands the application - the settings TOMLs (toml), an exported CSV (csv), a
    phased-array SNR log (phasedarray), a Chapter 10 recording's channel list and run, irig106's packet reading and
    TMATS decoding included (ch10), a calibration recording's extraction (calibration), step detection over a series the
    input describes (stepdetect), the DQE header and its DQM conversions (dqeheader), a recording's TMATS text, read by
    both readers (tmats), the CSV export, read back and written again (csvexport), Strip DQM/DQE Header on a
    recording, the file it writes read back (dqestrip), and Bit Error Rate's counting on a stream the input describes,
    held to a reference (prncheck), whole runs through the C ABI with any stream settings (run), the strip's TMATS
    rewrite (tmatsrate), the settings writers (tomlwrite), the plot's geometry (chart) and the clock's stamps (clock) -
    each get libFuzzer's inputs for -Seconds, mutated toward the branches no input has reached yet. Every source is
    instrumented (tests\fuzz\tmdq_fuzz.vcxproj, TmdqSanitize=fuzzer): an out-of-bounds access, a use after free, a
    double free, an exception that escapes, a hang (-Timeout) or a runaway allocation stops the target and fails the
    script.

    1. MSBuild builds out\<Configuration>-fuzz\tmdq_fuzz.exe with zero warnings, and the AddressSanitizer runtime is
       copied beside it (eng\common.ps1, Install-AsanRuntime).
    2. Each target runs from its committed seeds (tests\fuzz\seeds\<target>) and the corpus earlier runs grew
       (out\fuzz\corpus\<target>, gitignored, kept between runs so each run starts where the last one stopped).
    3. An input that broke a target is written to out\fuzz\crashes\<target>\ and named in the failure, with the
       command that replays it.

    -Replay runs each target once over its committed seeds and nothing more (libFuzzer's -runs=0: no mutation, no
    corpus), in seconds: CI's fuzz job does that, so every input that once broke a reader, kept as a seed, is checked
    on every pull request, the same way each time. The search itself is for here: run it for -Seconds 600, ten minutes
    a target, after a change to a reader and before every release (the cut-release skill's step).

    Works under Windows PowerShell 5.1 and PowerShell 7. If msbuild is not already on PATH, eng\env.ps1 is dot-sourced
    to import the Visual Studio 2022 tools.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\fuzz.ps1
            [-Target toml,csv,phasedarray,ch10,calibration,stepdetect,dqeheader,tmats,csvexport,dqestrip,
                     prncheck,dqe,ber,run,tmatsrate,tomlwrite,chart,clock]
                                                              [-Seconds 300 | -Replay] [-Configuration Debug|Release]
                                                              [-NoBuild] [-Jobs <n>]
        ... -Target    the targets to run, every one by default
        ... -Seconds   how long each runs (300 by default)
        ... -Replay    run each target over its committed seeds once, with no search (CI)
        ... -Timeout   the seconds one input may take before it counts as a hang (10 by default)
        ... -NoBuild   run the executable that is there
        ... -Jobs      how many targets run at once (1 by default); each target's output then goes to
                       out\fuzz\logs\<target>.log and is printed when it ends
#>
param(
    [ValidateSet('toml', 'csv', 'phasedarray', 'ch10', 'calibration', 'stepdetect', 'dqeheader', 'tmats',
        'csvexport', 'dqestrip', 'prncheck', 'dqe', 'ber', 'run', 'tmatsrate', 'tomlwrite', 'chart', 'clock')]
    [string[]]$Target = @('toml', 'csv', 'phasedarray', 'ch10', 'calibration', 'stepdetect', 'dqeheader', 'tmats',
        'csvexport', 'dqestrip', 'prncheck', 'dqe', 'ber', 'run', 'tmatsrate', 'tomlwrite', 'chart', 'clock'),
    [ValidateRange(1, 86400)]
    [int]$Seconds = 300,
    [ValidateRange(1, 3600)]
    [int]$Timeout = 10,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild,
    [switch]$Replay,
    [ValidateRange(1, 64)]
    [int]$Jobs = 1
)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$exe = Join-Path $root "out\$Configuration-fuzz\tmdq_fuzz.exe"

if (-not $NoBuild) {
    . (Join-Path $PSScriptRoot 'common.ps1')
    Initialize-MsvcEnvironment $PSScriptRoot
    New-Item -ItemType Directory -Force (Split-Path $exe) | Out-Null
    if (Test-Path $exe) { Remove-Item $exe -Force }   # a stale executable must never pass for a fresh build
    Write-Host "Building tmdq_fuzz ($Configuration, x64) ..."
    Invoke-MsbuildChecked (Join-Path $root 'tests\fuzz\tmdq_fuzz.vcxproj') $Configuration `
        -Log (Join-Path $root "out\fuzz_$Configuration.log") -Product $exe
    Install-AsanRuntime $exe
}
if (-not (Test-Path $exe)) { throw "the fuzz executable is not there: $exe (build it, or drop -NoBuild)" }

$failures = New-Object System.Collections.Generic.List[string]
$limit = $Timeout
$logs = Join-Path $root 'out\fuzz\logs'
$quiet = '^#\d+\s+(NEW|REDUCE|pulse)'   # libFuzzer's progress lines
$what = if ($Replay) { 'the seeds' } else { "$Seconds s" }

# What a target left in its crashes folder is what it found, whatever its exit code says.
function Add-Finding($run, [int]$code) {
    $found = @(Get-ChildItem $run.Crashes -File | Sort-Object LastWriteTime | Select-Object -Skip $run.Before)
    if ($code -ne 0 -or $found.Count -gt 0) {
        $kept = 'no input kept'
        if ($found.Count -gt 0) { $kept = ($found | ForEach-Object { $_.FullName }) -join ', ' }
        $failures.Add("$($run.Target) (exit $code): $kept")
    }
}

function Get-FuzzRun([string]$t) {
    $seeds = Join-Path $root "tests\fuzz\seeds\$t"
    $corpus = Join-Path $root "out\fuzz\corpus\$t"
    $crashes = Join-Path $root "out\fuzz\crashes\$t"
    New-Item -ItemType Directory -Force $corpus, $crashes | Out-Null
    # A recording's packets are larger than a text file's lines: the recording targets' seeds are the first 32 to 64
    # KiB of recordings, and the tmats seeds are whole TMATS texts of up to 16 KiB.
    # The text files the application reads get as much: a reader whose time grows with the square of a file's length
    # shows it there and not in 8 KiB.
    $maxLen = if ($t -in 'ch10', 'calibration', 'tmats', 'dqestrip', 'dqe', 'ber', 'run', 'tmatsrate', 'toml', 'csv',
        'phasedarray') { 65536 } else { 8192 }
    # The corpus first: libFuzzer writes the inputs it keeps to the first folder, and reads the seeds from the second.
    # A replay reads the seeds alone and stops once each has run (-runs=0).
    $inputs = if ($Replay) { @($seeds, '-runs=0') } else { @($corpus, $seeds, "-max_total_time=$Seconds") }
    $arguments = @($inputs) + @("-timeout=$limit", "-max_len=$maxLen", "-artifact_prefix=$crashes\",
                                '-print_final_stats=1')
    # The words of the format, for a reader whose keywords a mutation would seldom spell.
    $dictionary = Join-Path $root "tests\fuzz\dictionaries\$t.dict"
    if (Test-Path $dictionary) { $arguments += "-dict=$dictionary" }
    return @{ Target = $t; Crashes = $crashes; Arguments = $arguments
              Before = @(Get-ChildItem $crashes -File).Count; Log = Join-Path $logs "$t.log" }
}

try {
    if ($Jobs -eq 1) {
        foreach ($t in $Target) {
            $run = Get-FuzzRun $t
            Write-Host ''
            Write-Host "=== $t, $what" -ForegroundColor Cyan
            $env:TMDQ_FUZZ_TARGET = $t
            $previous = $ErrorActionPreference
            # 5.1 turns native stderr, where libFuzzer reports, into a terminating error.
            $ErrorActionPreference = 'Continue'
            $arguments = $run.Arguments
            & $exe @arguments 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -notmatch $quiet } | Out-Host
            $code = $LASTEXITCODE
            $ErrorActionPreference = $previous
            Add-Finding $run $code
        }
    } else {
        New-Item -ItemType Directory -Force $logs | Out-Null
        $waiting = New-Object System.Collections.Generic.Queue[string]
        foreach ($t in $Target) { $waiting.Enqueue($t) }
        $running = New-Object System.Collections.Generic.List[hashtable]
        while ($waiting.Count -gt 0 -or $running.Count -gt 0) {
            while ($waiting.Count -gt 0 -and $running.Count -lt $Jobs) {
                $run = Get-FuzzRun $waiting.Dequeue()
                # A started process takes a copy of this session's environment, so each gets its own target.
                $env:TMDQ_FUZZ_TARGET = $run.Target
                # Quoted for the command line; a backslash before the closing quote would escape it, so it is doubled.
                $line = ($run.Arguments | ForEach-Object { '"' + ($_ -replace '(\\+)$', '$1$1') + '"' }) -join ' '
                $run.Process = Start-Process -FilePath $exe -ArgumentList $line -NoNewWindow -PassThru `
                    -RedirectStandardError $run.Log -RedirectStandardOutput "$($run.Log).out"
                $null = $run.Process.Handle   # without this Windows PowerShell 5.1 loses the exit code
                Write-Host "started $($run.Target), $what"
                $running.Add($run)
            }
            Start-Sleep -Milliseconds 500
            foreach ($run in @($running | Where-Object { $_.Process.HasExited })) {
                $run.Process.WaitForExit()
                Write-Host ''
                Write-Host "=== $($run.Target), $what" -ForegroundColor Cyan
                Get-Content $run.Log, "$($run.Log).out" | Where-Object { $_ -notmatch $quiet } | Out-Host
                Add-Finding $run $run.Process.ExitCode
                $null = $running.Remove($run)
            }
        }
    }
} finally {
    Remove-Item Env:\TMDQ_FUZZ_TARGET -ErrorAction SilentlyContinue
}

Write-Host ''
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "  FOUND  $_" -ForegroundColor Red }
    Write-Host '  Replay one: set TMDQ_FUZZ_TARGET to the target, then run the exe with the input as its argument:'
    Write-Host "    `$env:TMDQ_FUZZ_TARGET = '<target>'; & '$exe' <input>"
    throw "$($failures.Count) target(s) found a defect"
}
if ($Replay) {
    Write-Host "Every seed ran clean: $($Target -join ', ')."
} else {
    Write-Host "Fuzzing found nothing: $($Target -join ', '), $Seconds s each."
}
