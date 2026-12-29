<#
.SYNOPSIS
    Builds the managed side (src\TmDq.Core and its tests) and runs the tests against the native core DLL.

.DESCRIPTION
    1. Requires out\<Configuration>\tmdq_core.dll (build it with eng\build_core_dll.ps1). The tests find
       it themselves; TMDQ_CORE_DLL overrides.
    2. `dotnet build` of the test project, treating warnings as errors (the project says so). The build merges a
       UTF-8 active-code-page manifest (assets\utf8codepage.manifest) into the test exe with mt.exe, which the
       project finds itself (eng\WindowsSdkTools.targets): no developer prompt is needed.
    3. Runs the test exe directly (an xunit v3 test project is an executable) and fails on a non-zero exit.

    -RepoFilesOnly runs RepoFilesTests alone, which reads the repository's files and never loads the core, so no core
    is needed: CI's `docs` job runs it for a pull request that changes documentation only.

    Works under Windows PowerShell 5.1 and PowerShell 7.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\test_dotnet.ps1 [-Configuration Debug|Release] [-NoBuild]
                                                                  [-RepoFilesOnly]
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild,
    [switch]$RepoFilesOnly,
    [int]$MaxSkipped = -1
)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found (install the .NET 10 SDK)' }

# The suite runs against the DLL of ITS configuration. The tests' own search (tests\TmDq.Core.Tests\Support\Env.cs)
# prefers Release, then Debug, so a Debug run with only a Release DLL built (or with both) would pass against the
# other configuration's core: refuse, as test_app.ps1 does, and hand the test exe the DLL it was asked for.
$setDllVariable = $false
if (-not $env:TMDQ_CORE_DLL -and -not $RepoFilesOnly) {
    $dll = Join-Path $root "out\$Configuration\tmdq_core.dll"
    if (-not (Test-Path $dll)) {
        throw "tmdq_core.dll has not been built for $Configuration`: " +
              "run eng\build_core_dll.ps1 -Configuration $Configuration"
    }
    $env:TMDQ_CORE_DLL = $dll
    $setDllVariable = $true
}

$project = Join-Path $root 'tests\TmDq.Core.Tests'
. (Join-Path $PSScriptRoot 'common.ps1')
$exe = Get-TestExePath $root 'TmDq.Core.Tests' $Configuration

$ErrorActionPreference = 'Continue'   # 5.1 turns native stderr into a terminating error
if (-not $NoBuild) {
    # A stale exe must not run if the build fails to write a new one.
    if (Test-Path $exe) { [System.IO.File]::Delete($exe) }
    Write-Host "Building TmDq.Core.Tests ($Configuration) ..."
    & dotnet build $project -c $Configuration -nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
}
if (-not (Test-Path $exe)) { throw "the test executable was not produced: $exe" }

Write-Host "Running $exe ..."
$testArguments = if ($RepoFilesOnly) { @('-class', 'TmDq.Core.Tests.RepoFilesTests') } else { @() }
try { & $exe @testArguments | Tee-Object -Variable output; $code = $LASTEXITCODE }
finally {
    if ($setDllVariable) { Remove-Item Env:TMDQ_CORE_DLL -ErrorAction SilentlyContinue }   # not the caller's session
}
if ($code -ne 0) { throw "the managed tests failed (exit $code)" }
Assert-MaxSkipped $output $MaxSkipped
Write-Host 'Managed tests passed.'
