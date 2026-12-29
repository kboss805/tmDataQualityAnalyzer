<#
.SYNOPSIS
    Builds the Avalonia application (src\TmDq.App) and its headless tests, and runs the tests.

.DESCRIPTION
    1. `dotnet build` of tests\TmDq.App.Tests, which builds the application with it, treating warnings as errors
       (the projects say so). The build merges the UTF-8 code-page manifest into the application exe and into the
       test exe with mt.exe, which the projects find themselves (eng\WindowsSdkTools.targets), and runs the package
       license check: no developer prompt is needed.
    2. Says which account, Windows session and kind of process the tests run under. The tests run on Avalonia's
       headless platform, which needs no window system; a CI runner has no desktop to show, and this line is the
       record of what the UI tests ran under there.
    3. Runs the test exe directly (an xunit v3 test project is an executable) and fails on a non-zero exit;
       -BuildOnly stops before this, for a script that runs tests of its own (eng\run_soak.ps1).

    OpenToChartTests process a committed recording through out\<Configuration>\tmdq_core.dll (build it
    with eng\build_core_dll.ps1; TMDQ_CORE_DLL overrides). Works under Windows PowerShell 5.1 and PowerShell 7.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\test_app.ps1 [-Configuration Debug|Release]
                                                                     [-NoBuild | -BuildOnly]
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild,
    [switch]$BuildOnly,
    [int]$MaxSkipped = -1
)
$ErrorActionPreference = 'Stop'
if ($NoBuild -and $BuildOnly) { throw '-NoBuild and -BuildOnly ask for nothing to be done' }

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found (install the .NET 10 SDK)' }

# The tests that open a recording process a recording through the native core, which the app finds beside itself: the
# build copies out\<Configuration>\tmdq_core.dll there when it exists. Say so here rather than let a dozen
# tests fail with "the processing core could not be loaded".
if (-not $env:TMDQ_CORE_DLL -and -not (Test-Path (Join-Path $root "out\$Configuration\tmdq_core.dll"))) {
    throw "tmdq_core.dll has not been built for $Configuration`: " +
          "run eng\build_core_dll.ps1 -Configuration $Configuration"
}

$project = Join-Path $root 'tests\TmDq.App.Tests'
. (Join-Path $PSScriptRoot 'common.ps1')
$exe = Get-TestExePath $root 'TmDq.App.Tests' $Configuration

$ErrorActionPreference = 'Continue'   # 5.1 turns native stderr into a terminating error
if (-not $NoBuild) {
    # A stale exe must not run if the build fails to write a new one.
    if (Test-Path $exe) { [System.IO.File]::Delete($exe) }
    Write-Host "Building TmDq.App.Tests ($Configuration) ..."
    & dotnet build $project -c $Configuration -nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
}
if (-not (Test-Path $exe)) { throw "the test executable was not produced: $exe" }
if ($BuildOnly) {
    Write-Host "Built $exe (not run: -BuildOnly)."
    return
}

$account = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$session = (Get-Process -Id $PID).SessionId
Write-Host ("Running as {0}, Windows session {1}, interactive: {2}" -f $account, $session,
            [Environment]::UserInteractive)

Write-Host "Running $exe ..."
& $exe | Tee-Object -Variable output
$code = $LASTEXITCODE
if ($code -ne 0) { throw "the app tests failed (exit $code)" }
Assert-MaxSkipped $output $MaxSkipped
Write-Host 'App tests passed.'
