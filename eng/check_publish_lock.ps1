<#
.SYNOPSIS
    Fails when the release publish restored a package that the committed lock files do not name, hash for hash.

.DESCRIPTION
    Each project's packages.lock.json pins every package it restores by version and by the SHA-512 of its contents,
    and CI restores in locked mode, which refuses anything else. The release publish cannot: a Native AOT publish
    makes the SDK add packages of its own (the AOT compiler, Microsoft.DotNet.ILCompiler, and its analyzers,
    Microsoft.NET.ILLink.Tasks) at the installed SDK's version, and locked mode refuses any reference the lock
    file does not hold
    (Directory.Build.props says so at length).

    So deploy\build_package.ps1 has the publish write the lock files of what it restored into a folder of its own
    (-p:TmDqPublishLockDir=<dir>, one <Project>.lock.json each) and runs this script on that folder. For every
    project there, every package the publish restored must be in the project's committed packages.lock.json, in the
    same section (the framework, or the framework and runtime), with the same version and the same content hash.
    The packages in $SdkOwned are the exception, and only those: they come with the SDK, as the runtime pack does,
    at its version, and are Microsoft's (the analyzers run in the build only; the AOT compiler links the .NET
    runtime into the exe, as the runtime pack's files are).

    DESIGN NOTE - this check must be able to FAIL. A folder with no lock file, a lock file whose project or whose
    committed lock file cannot be found, and a run that compared no package at all are failures, not passes.

    Works under Windows PowerShell 5.1 and PowerShell 7. Exit code: 0 when everything matches, 1 on a difference or
    when nothing could be compared, 2 for a bad invocation.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_publish_lock.ps1 -PublishLockDir <dir> [-Root <repo>]
#>
param(
    [string]$PublishLockDir,
    [string]$Root
)
$ErrorActionPreference = 'Stop'

# The SDK's own build-time packages, which a publish adds at the installed SDK's version. Nothing else is excused: a
# name added here is a package the release may take unpinned, so say why beside it.
$SdkOwned = @(
    'Microsoft.NET.ILLink.Tasks'    # the trim and AOT analyzers; runs in the build, ships nothing
    # The Native AOT compiler and the runtime it links into the exe: Microsoft's, at the SDK's runtime version, the
    # same code under the same license as the runtime pack, which is not pinned here either (the deps file names it
    # for the third-party notices).
    'Microsoft.DotNet.ILCompiler'
    'runtime.win-x64.Microsoft.DotNet.ILCompiler'
)

if (-not $PublishLockDir) {
    Write-Host 'usage: check_publish_lock.ps1 -PublishLockDir <dir> [-Root <repo>]'
    exit 2
}
if (-not $Root) { $Root = Join-Path $PSScriptRoot '..' }
if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
    Write-Host "no such folder: $Root"
    exit 2
}
$Root = (Resolve-Path -LiteralPath $Root).ProviderPath

function Read-Lock([string]$Path) {
    return (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json).dependencies
}

$published = @()
if (Test-Path -LiteralPath $PublishLockDir -PathType Container) {
    $published = @(Get-ChildItem -LiteralPath $PublishLockDir -Filter '*.lock.json' -File)
}
if ($published.Count -eq 0) {
    Write-Host "FAIL: cannot verify: no lock file in $PublishLockDir (did the publish get -p:TmDqPublishLockDir?)" `
        -ForegroundColor Red
    exit 1
}

$problems = New-Object System.Collections.Generic.List[string]
$compared = 0
$excused = New-Object System.Collections.Generic.List[string]
foreach ($file in $published) {
    $project = $file.Name -replace '\.lock\.json$', ''
    $csproj = @(Get-ChildItem -LiteralPath (Join-Path $Root 'src') -Filter "$project.csproj" -File -Recurse)
    if ($csproj.Count -ne 1) {
        $problems.Add("${project}: found $($csproj.Count) projects of that name under src\")
        continue
    }
    $committedPath = Join-Path $csproj[0].DirectoryName 'packages.lock.json'
    if (-not (Test-Path -LiteralPath $committedPath)) {
        $problems.Add("${project}: no committed packages.lock.json beside $($csproj[0].Name)")
        continue
    }
    $committed = Read-Lock $committedPath
    $restored = Read-Lock $file.FullName
    foreach ($section in $restored.PSObject.Properties) {
        $known = $null
        if ($committed) { $known = $committed.PSObject.Properties[$section.Name] }
        foreach ($package in $section.Value.PSObject.Properties) {
            $got = $package.Value
            if ($got.type -eq 'Project') { continue }
            $where = "${project} [$($section.Name)] $($package.Name) $($got.resolved)"
            if ($SdkOwned -contains $package.Name) {
                if (-not $excused.Contains("$($package.Name) $($got.resolved)")) {
                    $excused.Add("$($package.Name) $($got.resolved)")
                }
                continue
            }
            $want = $null
            if ($known) { $want = $known.Value.PSObject.Properties[$package.Name] }
            if (-not $want) { $problems.Add("${where}: not in the committed lock file"); continue }
            $compared++
            if ($want.Value.resolved -ne $got.resolved) {
                $problems.Add("${where}: the committed lock file has $($want.Value.resolved)")
            }
            elseif (-not $got.contentHash -or $want.Value.contentHash -cne $got.contentHash) {
                $problems.Add("${where}: its contents are not what the committed lock file records")
            }
        }
    }
}
if ($problems.Count -eq 0 -and $compared -eq 0) {
    $problems.Add('cannot verify: the publish restored no package to compare')
}

if ($problems.Count -gt 0) {
    Write-Host 'FAIL: the publish restored packages the committed lock files do not name:' -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host 'Do not ship this build. If a package version was changed on purpose, restore the solution'
    Write-Host '(dotnet restore tmdq.sln), read the lock files'' diff and commit it; otherwise find out what changed.'
    exit 1
}
$also = ''
if ($excused.Count -gt 0) { $also = "; the SDK's own, not compared: $($excused -join ', ')" }
Write-Host "PASS: $compared restored packages are the committed lock files', version and hash$also." `
    -ForegroundColor Green
exit 0
