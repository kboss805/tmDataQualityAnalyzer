<#
.SYNOPSIS
    Fails when a program file in the package is not signed by who should have signed it.

.DESCRIPTION
    "Validly signed" is not enough: anyone can buy a certificate. What the package holds that is not ours comes from
    two publishers ($Publishers below), and a file validly signed by anyone else is a dependency that was swapped or
    one nobody decided to ship.

    -AppDir <folder>      the staged application, or an unpacked portable ZIP. Every program file in it, in any
                          subfolder and whatever its extension (it is one when it starts with "MZ"), is checked:
                          tmDataQualityAnalyzer.exe and tmdq_core.dll at the top of the folder are ours, and every
                          other must be validly signed by one of the publishers. Ours are checked only when -Sha1
                          names the certificate; without it (before signing, or an unsigned build) they are listed.
    -ReleaseDir <folder>  the files of a published release: the MSI must be validly signed with the certificate -Sha1
                          names, and so must what is in the portable ZIP, as above. Both must be there.

    DESIGN NOTE - this check must be able to FAIL. A folder without our two files, and a release without its MSI or
    its portable ZIP, are failures, not passes.

    deploy\build_package.ps1 runs it before it signs and again after, and eng\check_release_hashes.ps1 -Record on what
    it downloaded, before it writes a release down as the project's. Works under Windows PowerShell 5.1 and
    PowerShell 7. Exit code: 0 when every signature is as it should be, 1 when one is not, 2 for a bad invocation.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_package_signatures.ps1 -AppDir <folder> [-Sha1 <thumbprint>]
        powershell -ExecutionPolicy Bypass -File eng\check_package_signatures.ps1 -ReleaseDir <folder> -Sha1 <...>
    -Publishers <name>,... replaces the list (the tests use it).
#>
param(
    [string]$AppDir,
    [string]$ReleaseDir,
    [string]$Sha1,
    # The organization (O=) of the certificate. Microsoft: SkiaSharp, HarfBuzzSharp and the Visual C++ runtime.
    # AvaloniaUI OU (its U has an umlaut, and this file is ASCII): ANGLE. Another name here is a publisher the release
    # trusts: say what it signs.
    [string[]]$Publishers = @('Microsoft Corporation', ('AvaloniaUI O' + [char]0xDC))
)
$ErrorActionPreference = 'Stop'

if ([bool]$AppDir -eq [bool]$ReleaseDir -or ($ReleaseDir -and -not $Sha1) -or -not $Publishers) {
    Write-Host 'usage: check_package_signatures.ps1 -AppDir <folder> [-Sha1 <thumbprint>]'
    Write-Host '   or  check_package_signatures.ps1 -ReleaseDir <folder> -Sha1 <thumbprint>'
    exit 2
}
$folder = "$AppDir$ReleaseDir"
if (-not (Test-Path -LiteralPath $folder -PathType Container)) {
    Write-Host "no such folder: $folder"
    exit 2
}
$folder = (Resolve-Path -LiteralPath $folder).ProviderPath.TrimEnd('\')

$ours = @('tmDataQualityAnalyzer.exe', 'tmdq_core.dll')
$problems = New-Object System.Collections.Generic.List[string]

function Test-ProgramFile([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { return $stream.ReadByte() -eq 0x4D -and $stream.ReadByte() -eq 0x5A }
    finally { $stream.Dispose() }
}

# The organization a certificate names. One field a line, so a comma in a name does not end it.
function Get-Organization($Certificate) {
    if (-not $Certificate) { return '' }
    foreach ($line in ($Certificate.SubjectName.Format($true) -split "`r?`n")) {
        if ($line -match '^O=(.*)$') { return $Matches[1].Trim().Trim('"') }
    }
    return ''
}

function Test-OurSignature([string]$Path, [string]$Label) {
    $s = Get-AuthenticodeSignature -LiteralPath $Path
    if ($s.Status -ne 'Valid') { $problems.Add("${Label}: not validly signed ($($s.Status))") }
    elseif ($s.SignerCertificate.Thumbprint -ne $Sha1) {
        $problems.Add("${Label}: signed by $(Get-Organization $s.SignerCertificate), not with certificate $Sha1")
    }
    else { Write-Host "  OK: $Label is signed with the project's certificate" }
}

function Test-AppFolder([string]$Dir) {
    $found = 0
    foreach ($file in (Get-ChildItem -LiteralPath $Dir -File -Recurse -Force)) {
        if (-not (Test-ProgramFile $file.FullName)) { continue }
        $relative = $file.FullName.Substring($Dir.Length + 1)
        if ($ours -contains $relative) {
            $found++
            if ($Sha1) { Test-OurSignature $file.FullName $relative }
            else { Write-Host "  ours, not checked: $relative" }
            continue
        }
        $s = Get-AuthenticodeSignature -LiteralPath $file.FullName
        $who = Get-Organization $s.SignerCertificate
        if ($s.Status -ne 'Valid') {
            $problems.Add("${relative}: not ours, and not validly signed by its publisher ($($s.Status))")
        }
        elseif ($Publishers -cnotcontains $who) {
            $problems.Add("${relative}: signed by '$who', which is not a publisher this package ships files from")
        }
        else { Write-Host "  OK: $relative is signed by $who" }
    }
    if ($found -ne $ours.Count) { $problems.Add("cannot verify: $Dir does not hold $($ours -join ' and ')") }
}

if ($AppDir) { Test-AppFolder $folder }
else {
    $msi = @(Get-ChildItem -LiteralPath $folder -File -Filter '*.msi')
    if ($msi.Count -eq 0) { $problems.Add('cannot verify: the release has no MSI') }
    foreach ($file in $msi) { Test-OurSignature $file.FullName $file.Name }

    $zip = @(Get-ChildItem -LiteralPath $folder -File -Filter '*_portable.zip')
    if ($zip.Count -eq 0) { $problems.Add('cannot verify: the release has no portable ZIP') }
    foreach ($file in $zip) {
        $unpacked = Join-Path ([IO.Path]::GetTempPath()) ('tmdq-signatures-' + [Guid]::NewGuid().ToString('N'))
        try {
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::ExtractToDirectory($file.FullName, $unpacked)
            # The ZIP holds one folder, and the application is in it.
            $top = @(Get-ChildItem -LiteralPath $unpacked -Force)
            if ($top.Count -eq 1 -and $top[0].PSIsContainer) { Test-AppFolder $top[0].FullName }
            else { $problems.Add("cannot verify: $($file.Name) does not hold one folder") }
        }
        finally {
            if (Test-Path -LiteralPath $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force }
        }
    }
}

if ($problems.Count -gt 0) {
    Write-Host 'FAIL: the signatures are not what the package should carry:' -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host 'Do not sign a file that is not ours, and do not add a publisher without knowing what it ships here.'
    exit 1
}
Write-Host 'PASS: every program file is signed by who should have signed it.' -ForegroundColor Green
exit 0
