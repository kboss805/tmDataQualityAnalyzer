<#
.SYNOPSIS
    Fails when the application's code uses anything the release's Native AOT compilation cannot keep.

.DESCRIPTION
    The release is published with Native AOT (deploy\build_package.ps1): every managed assembly compiled ahead of
    time into the exe, with no JIT and no reflection over code the compiler could not see. Code that needs either
    (reflection-based JSON, Marshal.SizeOf(Type), MethodBase from a stack frame) builds and passes every test, which
    run from IL, and throws only in the release: the first AOT build threw on two of them. The compiler's analyzers
    name such code where it is written, as warning IL2026, IL3050 or a sibling.

    This builds the application and the library with those analyzers on (IsAotCompatible) and the project's warnings
    as errors, into out\aot so the ordinary build's output is left alone. The analyzers come in a package the SDK adds
    at its own version (Microsoft.NET.ILLink.Tasks), which the committed lock files cannot hold for every SDK, so
    this restores as the release publish does: the lock files of what it restored go to out\aot\lock and
    eng\check_publish_lock.ps1 holds every other package to the committed lock files' versions and hashes.

    CI runs it after the app's tests. Works under Windows PowerShell 5.1 and PowerShell 7.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_aot.ps1
#>
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found (install the .NET 10 SDK)' }

$out = Join-Path $root 'out\aot'
$lock = Join-Path $out 'lock'
if (Test-Path $lock) { Remove-Item $lock -Recurse -Force }

# The artifacts layout gives each project its own bin and obj under out\aot, apart from the ordinary build's.
& dotnet build (Join-Path $root 'src\TmDq.App') -c Release -nologo -v minimal `
    -p:IsAotCompatible=true -p:UseArtifactsOutput=true "-p:ArtifactsPath=$out" "-p:TmDqPublishLockDir=$lock"
if ($LASTEXITCODE -ne 0) {
    throw 'the build with the Native AOT analyzers failed: code above that the release cannot run (IL2026, IL3050 ...)'
}

& powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check_publish_lock.ps1') -PublishLockDir $lock
if ($LASTEXITCODE -ne 0) { throw 'the analyzers'' restore took a package the committed lock files do not name' }

Write-Host 'Native AOT analysis: nothing the release cannot compile ahead of time.'
