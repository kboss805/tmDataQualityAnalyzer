<#
.SYNOPSIS
    Fails when the WiX tool or its UI extension is not, byte for byte, the one this repository builds the MSI with.

.DESCRIPTION
    WiX writes the MSI that is then signed, on the machine that holds the certificate. dotnet-tools.json pins its
    version only: a dotnet tool has no lock file, and neither has WiX's own extension cache. So the hashes are here,
    beside the version they belong to, and deploy\build_msi.ps1 asks for them before it runs either:
        -ToolPackage <folder>  the restored wix package (<global packages>\wix\<version>). Its .nupkg.metadata holds
                               the hash of the package's contents, which NuGet computed when it downloaded it: the
                               same number a packages.lock.json pins.
        -Extension <folder>    WixToolset.UI.wixext as WiX unpacked it (.wix\extensions\...\<version>). It must hold
                               one DLL, with the SHA-256 below.

    To move to another WiX: change dotnet-tools.json, then the version and both hashes here, in the same change. Take
    them from packages whose signatures verify (dotnet nuget verify --all <nupkg>), not from what this script
    prints.

    Works under Windows PowerShell 5.1 and PowerShell 7. Exit code: 0 when what was asked about matches, 1 when it does
    not or is not there, 2 for a bad invocation.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_wix.ps1 -Version <X.Y.Z> [-ToolPackage <folder>]
                                                                   [-Extension <folder>]
#>
param(
    [string]$Version,
    [string]$ToolPackage,
    [string]$Extension
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

$PinnedVersion = '6.0.2'
$ToolContentHash = 'ZpjF+k2DYIsi/vJitJUwnxoj847W3EQVy4pKAU/sD6yIqFU1MwdkaBwnKaD9lepTMZ0MlbhcC/Z0f+QlDzrdUg=='
$ExtensionSha256 = '7c7391e7b5abcab0f03b16c3476012fc31a33d89efd1b0d0e88ca98e58469d28'

if (-not $Version -or (-not $ToolPackage -and -not $Extension)) {
    Write-Host 'usage: check_wix.ps1 -Version <X.Y.Z> [-ToolPackage <folder>] [-Extension <folder>]'
    exit 2
}

$problems = @()
if ($Version -ne $PinnedVersion) {
    $problems += "WiX $Version has no hashes here (they are $PinnedVersion's): add them with the version"
}
else {
    if ($ToolPackage) {
        $metadata = Join-Path $ToolPackage '.nupkg.metadata'
        if (-not (Test-Path -LiteralPath $metadata)) { $problems += "the wix package is not at $ToolPackage" }
        else {
            $hash = [string](Get-Content -LiteralPath $metadata -Raw | ConvertFrom-Json).contentHash
            if ($hash -cne $ToolContentHash) { $problems += "the wix package's contents hash to '$hash'" }
        }
    }
    if ($Extension) {
        $dlls = @(Get-ChildItem -LiteralPath $Extension -Filter '*.dll' -File -Recurse -ErrorAction SilentlyContinue)
        if ($dlls.Count -ne 1) { $problems += "$($dlls.Count) DLLs in $Extension, where the UI extension is one" }
        else {
            $hash = Get-Sha256 $dlls[0].FullName
            if ($hash -ne $ExtensionSha256) { $problems += "$($dlls[0].Name) hashes to $hash" }
        }
    }
}
if ($problems.Count -gt 0) {
    Write-Host 'FAIL: this is not the WiX the MSI is built with:' -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "  OK: WiX $Version is the pinned one"
exit 0
