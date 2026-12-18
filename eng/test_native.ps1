<#
.SYNOPSIS
    Builds and runs the native core's tests (tests\core, doctest).

.DESCRIPTION
    1. MSBuild builds tests\core\tmdq_core_tests.vcxproj for x64 in the chosen configuration.
    2. The build log is scanned: any compiler warning fails the script (the project's zero-warning rule).
    3. `dumpbin /dependents` must show only allowed DLLs among the executable's imports: the same allow-list as
       the core's own (eng\common.ps1).
    4. The executable is run; its exit code is the result. Arguments after -- go to doctest (for example
       --list-test-cases, or -tc="TomlDocument*" to run some).

    Output: out\<Configuration>\tmdq_core_tests.exe, out\obj\ for intermediates (gitignored).

    -Sanitize builds and runs the suite under AddressSanitizer (MSVC's /fsanitize=address, src\core\tmdq_native.props):
    every source instrumented, irig106 included, so an out-of-bounds access, a use after free or a double free stops
    the run with a report naming the line, where a plain build passes or crashes somewhere else. It goes to
    out\<Configuration>-asan\, apart from the plain build, with the sanitizer's runtime DLL copied beside it (the only
    import the allow-list admits for it). The suite takes about 1.7 times as long. CI runs it in Release (the
    native-asan job).

    Works under Windows PowerShell 5.1 and PowerShell 7. If msbuild is not already on PATH (a plain shell rather
    than a developer prompt), eng\env.ps1 is dot-sourced to import the Visual Studio 2022 tools.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\test_native.ps1 [-Configuration Debug|Release] [-Rebuild]
                                                                     [-NoBuild] [-Sanitize]
        ... -Rebuild      clean first (do this after deleting or renaming a header)
        ... -NoBuild      run the executable that is there
        ... -Sanitize     under AddressSanitizer, in out\<Configuration>-asan\
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Rebuild,
    [switch]$NoBuild,
    [switch]$Sanitize,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$DoctestArgs
)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$flavor = if ($Sanitize) { "$Configuration-asan" } else { $Configuration }
$outDir = Join-Path $root "out\$flavor"
$exe = Join-Path $outDir 'tmdq_core_tests.exe'
# The AddressSanitizer runtime the instrumented executable imports (x64, the C runtime as a DLL).
$asanDll = 'clang_rt.asan_dynamic-x86_64.dll'

if (-not $NoBuild) {
    . (Join-Path $PSScriptRoot 'common.ps1')
    Initialize-MsvcEnvironment $PSScriptRoot

    New-Item -ItemType Directory -Force $outDir | Out-Null
    $log = Join-Path $root "out\test_native_$flavor.log"
    if (Test-Path $exe) { Remove-Item $exe -Force }   # a stale executable must never pass for a fresh build

    Write-Host "Building tmdq_core_tests ($flavor, x64) ..."
    # Built, and with zero compiler warnings (the project's zero-warning rule): see eng\common.ps1.
    $props = if ($Sanitize) { @('TmdqSanitize=address') } else { @() }
    Invoke-MsbuildChecked (Join-Path $root 'tests\core\tmdq_core_tests.vcxproj') $Configuration `
        -Rebuild:$Rebuild $log $exe -Property $props

    if ($Sanitize) {
        # The runtime comes with the compiler (vcvars sets VCToolsInstallDir); beside the exe, it is found without
        # PATH, and -NoBuild runs from any shell.
        $runtime = Join-Path $env:VCToolsInstallDir "bin\Hostx64\x64\$asanDll"
        if (-not (Test-Path $runtime)) { throw "the AddressSanitizer runtime is not there: $runtime" }
        Copy-Item $runtime $outDir -Force
        $deps = Assert-ImportsAllowed $exe -Also ('^' + [regex]::Escape($asanDll) + '$')
        # Without the runtime among its imports, nothing was instrumented, and a pass would prove nothing.
        if ($deps -notcontains $asanDll) { throw "the executable does not import ${asanDll}: it was not instrumented" }
    }
    else {
        $null = Assert-ImportsAllowed $exe
    }
}
if (-not (Test-Path $exe)) { throw "the test executable is not there: $exe (build it, or drop -NoBuild)" }

Write-Host "Running $exe ..."
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& $exe @DoctestArgs
$code = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($code -ne 0) { throw "the native tests failed (exit $code)" }
Write-Host 'Native tests passed.'
