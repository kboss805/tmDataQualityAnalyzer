<#
.SYNOPSIS
    Fails when a built exe or DLL lacks one of the mitigations the release is built with.

.DESCRIPTION
    Each of these is one switch in a project file, and a build without it works just as well, so nothing but a look at
    the binary says it went missing. This reads the file's own headers:
        - ASLR (/DYNAMICBASE) with 64-bit addresses (/HIGHENTROPYVA), and DEP (/NXCOMPAT)
        - Control Flow Guard (/guard:cf): the header's flag, and the load configuration saying that the code was
          instrumented and that the table of valid targets is there. The flag alone protects nothing.
        - CET shadow stack compatibility (/CETCOMPAT)
        - the exception continuation table (/guard:ehcont), which only our own C++ has: -EhContinuation asks for it
    The projects set them in src\core\tmdq_native.props (tmdq_core.dll) and src\TmDq.App\TmDq.App.csproj (the exe).

    DESIGN NOTE - this check must be able to FAIL. A file that is missing, is not a 64-bit PE file or has no load
    configuration is a failure, not a pass.

    eng\build_core_dll.ps1 runs it on the Release core and deploy\build_package.ps1 on the published exe. Works
    under Windows PowerShell 5.1 and PowerShell 7. Exit code: 0 when all are there, 1 when one is missing or the file
    cannot be read, 2 for a bad invocation.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_hardening.ps1 -File <exe or dll> [-EhContinuation]
#>
param(
    [string]$File,
    [switch]$EhContinuation
)
$ErrorActionPreference = 'Stop'

if (-not $File) {
    Write-Host 'usage: check_hardening.ps1 -File <exe or dll> [-EhContinuation]'
    exit 2
}
if (-not (Test-Path -LiteralPath $File -PathType Leaf)) {
    Write-Host "cannot check ${File}: there is no such file" -ForegroundColor Red
    exit 1
}
$name = Split-Path $File -Leaf
$bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $File).ProviderPath)

function Read-U16([long]$At) { return [int][BitConverter]::ToUInt16($bytes, $At) }
function Read-U32([long]$At) { return [long][BitConverter]::ToUInt32($bytes, $At) }

# Where an address of the loaded image is in the file.
function ConvertTo-FileOffset([long]$Rva) {
    for ($i = 0; $i -lt $sections; $i++) {
        $s = $sectionTable + 40 * $i
        $start = Read-U32 ($s + 12)
        if ($Rva -ge $start -and $Rva -lt $start + (Read-U32 ($s + 16))) { return $Rva - $start + (Read-U32 ($s + 20)) }
    }
    throw "address $Rva is in no section"
}

$missing = @()
try {
    $pe = Read-U32 0x3C
    if ((Read-U16 0) -ne 0x5A4D -or (Read-U32 $pe) -ne 0x4550) { throw 'it is not a PE file' }
    $sections = Read-U16 ($pe + 6)
    $optional = $pe + 24
    $sectionTable = $optional + (Read-U16 ($pe + 20))
    if ((Read-U16 $optional) -ne 0x20B) { throw 'it is not a 64-bit PE file' }

    $header = Read-U16 ($optional + 70)
    if (-not ($header -band 0x0040)) { $missing += 'ASLR (/DYNAMICBASE)' }
    if (-not ($header -band 0x0020)) { $missing += '64-bit ASLR (/HIGHENTROPYVA)' }
    if (-not ($header -band 0x0100)) { $missing += 'DEP (/NXCOMPAT)' }

    $loadConfig = Read-U32 ($optional + 112 + 8 * 10)
    if ($loadConfig -eq 0) { throw 'it has no load configuration' }
    $guard = Read-U32 ((ConvertTo-FileOffset $loadConfig) + 144)
    # 0x100: the code was instrumented; 0x400: the table of valid call targets is present.
    if (-not ($header -band 0x4000) -or ($guard -band 0x500) -ne 0x500) {
        $missing += 'Control Flow Guard (/guard:cf)'
    }
    if ($EhContinuation -and -not ($guard -band 0x400000)) {
        $missing += 'the exception continuation table (/guard:ehcont)'
    }

    # CET is a bit of a debug directory entry of its own (type 20, the extended DLL characteristics).
    $shadowStack = $false
    $debug = Read-U32 ($optional + 112 + 8 * 6)
    if ($debug -ne 0) {
        $entries = (Read-U32 ($optional + 112 + 8 * 6 + 4)) / 28
        $at = ConvertTo-FileOffset $debug
        for ($i = 0; $i -lt $entries; $i++) {
            $entry = $at + 28 * $i
            if ((Read-U32 ($entry + 12)) -eq 20 -and ((Read-U32 (Read-U32 ($entry + 24))) -band 1)) {
                $shadowStack = $true
            }
        }
    }
    if (-not $shadowStack) { $missing += 'CET shadow stacks (/CETCOMPAT)' }
}
catch {
    Write-Host "cannot check ${name}: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}

if ($missing.Count -gt 0) {
    Write-Host "FAIL: $name was built without $($missing -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "  OK: $name has ASLR, DEP, Control Flow Guard and CET$(if ($EhContinuation) { ', EH continuation too' })"
exit 0
