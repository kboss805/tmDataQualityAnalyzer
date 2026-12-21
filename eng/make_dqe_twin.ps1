<#
.SYNOPSIS
    Makes the DQE twin of the full PRN-AGC recording: channels 11 to 14 in DQE frames, every other packet copied.

.DESCRIPTION
    Version 4.0's test data (docs\future_plans\v4-dqm-dqe.md, phase 1). Builds tests\tools\dqegen (warning-clean, like
    every native build here) and runs it on tests\data\prn_agc_testfile, full.ch10, which is local only, writing beside
    it:

        tests\data\prn_agc_testfile, dqe twin.ch10         about 4.7 GB, never committed (tests\.gitignore)
        tests\data\prn_agc_testfile, dqe twin.blocks.csv   a row a block: its channel, time and DQM, or "missed"

    A twin of DQM/DQE streams only (the user, 2026-12-20): channels 11 to 14, the four PRN15 streams (sync 334AABBF,
    32,767-bit frames, bytes swapped), are each wrapped; channel 26, the receivers' AGC, is copied as it is. Each
    channel's bits become 4096-bit payloads; each block's header follows the two-state rule: DQM 43690 (BEP 1e-8) when
    the app's Frame Sync scan saw every bit of the block in lock on the original, a damaged header otherwise. Each
    channel's TMATS bit rate rises by 4144 / 4096. Every packet keeps its time tag. It reads the recording twice (the
    first pass scans the four channels at once) and takes a few minutes.

    The native tests that read the twin ("... the full PRN-AGC twin ...") are skipped while it is absent.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\make_dqe_twin.ps1 [-Configuration Release|Debug] [-DataDir <dir>]

    -DataDir reads and writes another tests\data than this checkout's: a worktree's run pointed at the main checkout's,
    where the full recording is.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$DataDir = ''
)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'common.ps1')

$data = if ($DataDir) { $DataDir } else { Join-Path $root 'tests\data' }
$recording = Join-Path $data 'prn_agc_testfile, full.ch10'
$twin = Join-Path $data 'prn_agc_testfile, dqe twin.ch10'
$blocks = Join-Path $data 'prn_agc_testfile, dqe twin.blocks.csv'
if (-not (Test-Path -LiteralPath $recording)) {
    throw "the full PRN-AGC recording is not here: $recording (it is local only, never committed)"
}

Initialize-MsvcEnvironment $PSScriptRoot
$exe = Join-Path $root "out\$Configuration\dqegen.exe"
$log = Join-Path $root "out\build_dqegen_$Configuration.log"
if (Test-Path $exe) { Remove-Item $exe -Force }   # a stale tool must never pass for a fresh build
Write-Host "Building dqegen ($Configuration, x64) ..."
Invoke-MsbuildChecked (Join-Path $root 'tests\tools\dqegen\dqegen.vcxproj') $Configuration -Log $log -Product $exe

Write-Host "Writing the twin of $recording ..."
& $exe twin $recording $twin $blocks --channel 11,12,13,14 --pattern 334AABBF --bits 32767 --payload 4096 --dqm 43690
if ($LASTEXITCODE -ne 0) { throw "dqegen failed (exit $LASTEXITCODE)" }
Write-Host ("  {0}  {1:N0} bytes" -f $twin, (Get-Item -LiteralPath $twin).Length)
Write-Host ("  {0}  {1:N0} bytes" -f $blocks, (Get-Item -LiteralPath $blocks).Length)
