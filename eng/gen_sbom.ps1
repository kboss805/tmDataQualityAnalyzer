<#
.SYNOPSIS
    Writes the release's software bill of materials (SBOM): what the application is made of, in CycloneDX 1.6 JSON.

.DESCRIPTION
    A user, or a tool of theirs, reads an SBOM to know which third-party code a program carries and at which version,
    so that an advisory against one of them can be matched to this release without asking us. deploy\build_package.ps1
    writes it beside the packages, after signing, and it is attached to the GitHub release
    (tmDataQualityAnalyzer-vX.Y.Z_sbom.cdx.json). It lists:

      - the application itself (metadata.component), under GPL-3.0-only;
      - every package and the .NET runtime pack the publish's exe is compiled from or ships beside it, from the
        publish's deps file (eng\common.ps1's Get-ShippedPackage, which THIRD-PARTY-NOTICES.txt is made from too),
        each with its package URL (pkg:nuget/...), the SHA-512 NuGet recorded for it and the license its .nuspec
        declares;
      - the Native AOT compiler's runtime, which the AOT link puts into the exe (runtime.win-x64.Microsoft.DotNet.
        ILCompiler, from the publish's own lock file: -PublishLockDir);
      - the irig106 library compiled into tmdq_core.dll, at the version its config.h names;
      - the Visual C++ runtime DLLs beside tmdq_core.dll, at their file versions;
      - every file in the staged application folder (-AppDir) with its SHA-256, read after signing: these are the
        bytes the installer and the portable ZIP carry.

    Works under Windows PowerShell 5.1 and PowerShell 7. ASCII only (Windows PowerShell reads a script with no byte
    order mark in the active code page).

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\gen_sbom.ps1 -DepsFile <deps.json> -AppDir <folder>
                   -Version <X.Y.Z> -Out <file> [-PublishLockDir <dir>] [-PackagesFolder <folder>] [-NoNativeCore]
#>
param(
    [Parameter(Mandatory = $true)] [string]$DepsFile,
    [Parameter(Mandatory = $true)] [string]$AppDir,
    [Parameter(Mandatory = $true)] [string]$Version,
    [Parameter(Mandatory = $true)] [string]$Out,
    [string]$PublishLockDir,
    [string]$PackagesFolder,
    # Leave out irig106 (for a package that does not ship tmdq_core.dll; the tests use it).
    [switch]$NoNativeCore
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'common.ps1')

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "-Version must be X.Y.Z, not '$Version'" }
if (-not (Test-Path -LiteralPath $AppDir -PathType Container)) { throw "no application folder at $AppDir" }

function ConvertTo-Hex([byte[]]$Bytes) { return ([BitConverter]::ToString($Bytes) -replace '-', '').ToLowerInvariant() }

# The license a package's .nuspec declares: an SPDX expression, or the name of the file it ships its license in.
function Get-NuspecLicense([string]$Dir, [string]$Id) {
    $nuspec = Join-Path $Dir ($Id.ToLowerInvariant() + '.nuspec')
    if (-not (Test-Path -LiteralPath $nuspec)) { return $null }
    [xml]$x = Get-Content -LiteralPath $nuspec -Raw -Encoding UTF8
    $m = $x.package.metadata
    if ($m.license -and $m.license.type -eq 'expression') {
        return [ordered]@{ expression = "$($m.license.'#text')".Trim() }
    }
    if ($m.license -and $m.license.type -eq 'file') {
        return [ordered]@{ license = [ordered]@{ name = "See $($m.license.'#text') in the package" } }
    }
    if ($m.licenseUrl) {
        return [ordered]@{ license = [ordered]@{ name = 'See the license URL'; url = "$($m.licenseUrl)" } }
    }
    return $null
}

function ConvertTo-Component([string]$Name, [string]$Ver, [string]$Purl, [object]$License, [object[]]$Hashes,
                     [string]$Supplier, [string]$Note) {
    $c = [ordered]@{ type = 'library'; 'bom-ref' = $(if ($Purl) { $Purl } else { "$Name@$Ver" }); name = $Name }
    if ($Ver) { $c.version = $Ver }
    if ($Supplier) { $c.supplier = [ordered]@{ name = $Supplier } }
    if ($Hashes) { $c.hashes = @($Hashes) }
    if ($License) { $c.licenses = @($License) }
    if ($Purl) { $c.purl = $Purl }
    if ($Note) { $c.description = $Note }
    return $c
}

$components = New-Object System.Collections.Generic.List[object]

# --- The packages and the runtime pack, from the deps file. ---
$shipped = Get-ShippedPackage $DepsFile
$folders = Get-PackageFolder $root $PackagesFolder
foreach ($p in ($shipped | Sort-Object Id)) {
    $dir = Find-PackageDirectory $p $folders
    $hashes = @()
    if ($p.Sha512 -match '^sha512-(.+)$') {
        $hashes = @([ordered]@{ alg = 'SHA-512'; content = (ConvertTo-Hex ([Convert]::FromBase64String($Matches[1]))) })
    }
    $note = if ($p.Type -eq 'runtimepack') { 'The .NET runtime, compiled into the exe by Native AOT' } else { '' }
    $purl = "pkg:nuget/$($p.Id)@$($p.Version)"
    $components.Add((ConvertTo-Component $p.Id $p.Version $purl (Get-NuspecLicense $dir $p.Id) $hashes '' $note))
}

# --- The Native AOT runtime the link puts into the exe: the SDK adds its package, at the SDK's version, to the
# publish's restore, which wrote what it took into -PublishLockDir. ---
if ($PublishLockDir) {
    $lock = Join-Path $PublishLockDir 'TmDq.App.lock.json'
    if (-not (Test-Path -LiteralPath $lock)) { throw "no TmDq.App.lock.json in $PublishLockDir" }
    $graph = (Get-Content -LiteralPath $lock -Raw -Encoding UTF8 | ConvertFrom-Json).dependencies
    $found = $null
    foreach ($section in $graph.PSObject.Properties) {
        $entry = $section.Value.'runtime.win-x64.Microsoft.DotNet.ILCompiler'
        if ($entry) { $found = $entry; break }
    }
    if (-not $found) { throw "$lock has no runtime.win-x64.Microsoft.DotNet.ILCompiler: was it a Native AOT publish?" }
    $id = 'runtime.win-x64.Microsoft.DotNet.ILCompiler'
    $hash = [ordered]@{ alg = 'SHA-512'; content = (ConvertTo-Hex ([Convert]::FromBase64String($found.contentHash))) }
    $components.Add((ConvertTo-Component $id $found.resolved "pkg:nuget/$id@$($found.resolved)" `
                                  ([ordered]@{ expression = 'MIT' }) @($hash) '' `
                                  'The Native AOT runtime (garbage collector, type system), linked into the exe'))
}

# --- The library compiled into the native core. ---
if (-not $NoNativeCore) {
    $config = Join-Path $root 'third_party\irig106\include\config.h'
    $m = [regex]::Match([IO.File]::ReadAllText($config), '#define\s+VERSION\s+"([^"]+)"')
    if (-not $m.Success) { throw "no VERSION in $config" }
    $bsd = [ordered]@{ license = [ordered]@{ id = 'BSD-3-Clause' } }
    # The commit the vendored files were compared with (docs\guide.md, Protected Files): its version number alone does
    # not say which sources they are.
    $commit = '1e9c5d731566c20868e94d6617faa3e1f4d594a4'
    $irig = ConvertTo-Component 'irig106' $m.Groups[1].Value "pkg:github/bbaggerman/irig106lib@$commit" $bsd @() `
                                'irig106.org' 'The IRIG 106 Chapter 10 library, compiled into tmdq_core.dll'
    $irig.externalReferences = @([ordered]@{ type = 'vcs'; url = 'https://github.com/bbaggerman/irig106lib' })
    $components.Add($irig)
}

# --- The Visual C++ runtime beside tmdq_core.dll (the package script copies the ones it imports). ---
foreach ($f in (Get-ChildItem -LiteralPath $AppDir -File |
                Where-Object { $_.Name -match '^(MSVCP|VCRUNTIME|CONCRT|VCCORLIB)\d+[_A-Za-z0-9]*\.dll$' } |
                Sort-Object Name)) {
    $ver = ($f.VersionInfo.FileVersion -replace '\s.*$', '')
    $hash = [ordered]@{ alg = 'SHA-256'; content = (Get-Sha256 $f.FullName) }
    $components.Add((ConvertTo-Component $f.BaseName $ver '' $null @($hash) 'Microsoft Corporation' `
                                  'The Visual C++ runtime tmdq_core.dll imports'))
}

# --- Every file the application folder holds, as shipped (after signing). ---
$files = @(Get-ChildItem -LiteralPath $AppDir -File -Recurse | Sort-Object FullName)
if ($files.Count -eq 0) { throw "$AppDir holds no files" }
$base = (Resolve-Path -LiteralPath $AppDir).ProviderPath.TrimEnd('\') + '\'
foreach ($f in $files) {
    $relative = $f.FullName.Substring($base.Length).Replace('\', '/')
    $components.Add([ordered]@{
        type = 'file'; 'bom-ref' = "file:$relative"; name = $relative
        hashes = @([ordered]@{ alg = 'SHA-256'; content = (Get-Sha256 $f.FullName) })
    })
}

$app = [ordered]@{
    type = 'application'; 'bom-ref' = 'tmDataQualityAnalyzer'; name = 'tmDataQualityAnalyzer'; version = $Version
    supplier = [ordered]@{ name = 'tmDataQualityAnalyzer project' }
    licenses = @([ordered]@{ license = [ordered]@{ id = 'GPL-3.0-only' } })
    externalReferences = @([ordered]@{ type = 'vcs'; url = 'https://github.com/kboss805/tmDataQualityAnalyzer' })
}
$libraries = @($components | Where-Object { $_.type -eq 'library' } | ForEach-Object { $_.'bom-ref' })
$bom = [ordered]@{
    bomFormat = 'CycloneDX'; specVersion = '1.6'
    serialNumber = 'urn:uuid:' + [guid]::NewGuid().ToString()
    version = 1
    metadata = [ordered]@{
        timestamp = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
        tools = [ordered]@{ components = @([ordered]@{ type = 'application'; name = 'eng/gen_sbom.ps1' }) }
        component = $app
    }
    components = @($components.ToArray())
    dependencies = @([ordered]@{ ref = 'tmDataQualityAnalyzer'; dependsOn = $libraries })
}

$dirOut = Split-Path -Parent $Out
if ($dirOut -and -not (Test-Path $dirOut)) { New-Item -ItemType Directory -Force -Path $dirOut | Out-Null }
[IO.File]::WriteAllText($Out, ($bom | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding($false)))
Write-Output ('SBOM: {0} libraries, {1} files -> {2}' -f $libraries.Count, $files.Count, $Out)
