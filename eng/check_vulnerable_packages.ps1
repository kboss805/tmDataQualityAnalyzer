<#
.SYNOPSIS
    Fails when a NuGet package any project restores, transitive ones included, has a published advisory.

.DESCRIPTION
    Dependabot cannot say so here: GitHub reads the versions from the project files, which hold none (they are in
    Directory.Packages.props and the lock files), so the packages the application ships have no version there to match
    an advisory against. NuGet's own audit does match them, as an error, but only when something builds. This asks
    nuget.org about every .NET project under src\ and tests\, and .github\workflows\package-advisories.yml runs it
    every week.

    DESIGN NOTE - this check must be able to FAIL. No project, a project dotnet gave no answer for, a problem it
    reported and an answer that does not parse are failures, not passes.

    -Report <file> reads one answer of `dotnet list package --format json` from a file and asks nothing (the tests use
    it). Works under Windows PowerShell 5.1 and PowerShell 7. Exit code: 0 when no package has an advisory, 1 when one
    has or the question was not answered.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_vulnerable_packages.ps1
#>
param([string]$Report)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

$problems = New-Object System.Collections.Generic.List[string]
$script:answered = 0

# Reads one answer: each project in it, and each package it lists, which with --vulnerable is one with an advisory.
function Read-Answer([string]$Json, [string]$Asked) {
    try { $answer = $Json | ConvertFrom-Json } catch { $answer = $null }
    if (-not $answer -or -not $answer.projects) {
        $problems.Add("cannot verify ${Asked}: dotnet's answer names no project")
        return
    }
    foreach ($p in $answer.problems) { if ($p) { $problems.Add("cannot verify ${Asked}: $($p.text)") } }
    foreach ($project in $answer.projects) {
        $script:answered++
        $name = [IO.Path]::GetFileNameWithoutExtension([string]$project.path)
        foreach ($framework in $project.frameworks) {
            foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) {
                if (-not $package) { continue }
                $why = @($package.vulnerabilities | Where-Object { $_ } |
                         ForEach-Object { "$($_.severity) $($_.advisoryurl)" }) -join ', '
                $problems.Add("${name}: $($package.id) $($package.resolvedVersion): $why")
            }
        }
    }
}

if ($Report) { Read-Answer ([IO.File]::ReadAllText((Resolve-Path -LiteralPath $Report).ProviderPath)) $Report }
else {
    # One at a time: the solution also holds the native projects, which dotnet cannot list.
    $projects = @(Get-ChildItem -LiteralPath (Join-Path $root 'src'), (Join-Path $root 'tests') -Recurse `
                      -Filter '*.csproj' -File)
    foreach ($project in $projects) {
        Write-Host "Asking about $($project.BaseName) ..."
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'   # 5.1 turns native stderr into a terminating error
        # The audit is this script's own question: NuGet's would stop the restore before the answer names the package.
        & dotnet restore $project.FullName -p:NuGetAudit=false --verbosity quiet | Out-Host
        $restored = $LASTEXITCODE -eq 0
        $json = & dotnet list $project.FullName package --vulnerable --include-transitive --no-restore --format json |
            Out-String
        $listed = $LASTEXITCODE -eq 0
        $ErrorActionPreference = $previous
        if (-not $restored -or -not $listed) {
            $problems.Add("cannot verify $($project.BaseName): dotnet failed")
        }
        Read-Answer $json $project.BaseName
    }
}
if ($script:answered -eq 0) { $problems.Add('cannot verify: no project was asked about') }

if ($problems.Count -gt 0) {
    Write-Host 'FAIL: a package has an advisory, or the question was not answered:' -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "PASS: no package of the $($script:answered) projects has a published advisory." -ForegroundColor Green
exit 0
