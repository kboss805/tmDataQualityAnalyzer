<#
.SYNOPSIS
    Fails when a published release is no longer what eng\release-hashes.txt says it was.

.DESCRIPTION
    Every release's files are on GitHub's release page, and that page is what a user downloads from. Whoever gets
    into the account could replace a file there, move a tag to another commit, or publish a release of their own, and
    nothing would say so: GitHub shows a digest for each file, but it is the digest of whatever is there now.

    eng\release-hashes.txt is the other half: for each release, the commit its tag names and the SHA-256 of each of
    its files, committed on main (which is protected) when the release was made. This script compares the two and
    fails on any difference:
        - a listed release that is gone, or a release that is not listed
        - a tag that names another commit
        - a file that is gone, a file that is not listed, or a file whose SHA-256 differs
    It reads GitHub's own record of each file's digest, which GitHub computes when the file is uploaded; -Download
    also downloads every file and hashes it here, so the answer does not rest on that record. Draft releases are not
    read: they are not public, and a read-only token cannot see them.

    DESIGN NOTE - this check must be able to FAIL. An empty list, a list that does not parse, and a GitHub that
    returned no releases are failures, not passes: a check that had nothing to compare must not read as a clean
    result.

    .github\workflows\release-hashes.yml runs it weekly with -Download. After a release is published, -Record adds
    it to the list (cut-release's last step), in a pull request of its own:
        -Record <tag>      downloads that release's files, hashes them, checks them against GitHub's record, and
                           writes the release at the top of the list.
        -LocalDir <dir>    with -Record: each file must also be byte for byte the file of the same name in <dir>
                           (deploy\, where the package script left what was signed and tested). Use it: the list
                           then records what was built, not merely what GitHub holds.

    -State <file> reads the releases from a JSON file in place of GitHub (the tests use it): an array of
    { "tag", "commit", "assets": [ { "name", "sha256" } ] }.

    Needs gh and git (GitHub's runners have both; gh reads GH_TOKEN there). Works under Windows PowerShell 5.1 and
    PowerShell 7. Exit code: 0 when everything matches, 1 on a difference or when nothing could be compared, 2 for a
    bad invocation or a list that does not parse.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\check_release_hashes.ps1 [-Download [-Only <tag>,...]]
        powershell -ExecutionPolicy Bypass -File eng\check_release_hashes.ps1 -Record v3.9.0 -LocalDir deploy
#>
param(
    [string]$List,
    [string]$Repo = 'kboss805/tmDataQualityAnalyzer',
    [switch]$Download,
    [string[]]$Only,
    [string]$Record,
    [string]$LocalDir,
    [string]$State
)
$ErrorActionPreference = 'Stop'
# Invoke-WebRequest is not used, but gh's children inherit nothing from this; it keeps 5.1 quiet if one is added.
$ProgressPreference = 'SilentlyContinue'

if (-not $List) { $List = Join-Path $PSScriptRoot 'release-hashes.txt' }
# Combine returns $List itself when it is rooted; .NET's own current directory is not PowerShell's.
$List = [IO.Path]::GetFullPath([IO.Path]::Combine((Get-Location).Path, $List))

function Exit-Usage([string]$Message) {
    Write-Host $Message -ForegroundColor Red
    Write-Host 'usage: check_release_hashes.ps1 [-Download [-Only <tag>,...]]   or   -Record <tag> [-LocalDir <dir>]'
    exit 2
}

if ($Record -and ($Download -or $Only)) { Exit-Usage '-Record takes neither -Download nor -Only.' }
if ($LocalDir -and -not $Record) { Exit-Usage '-LocalDir goes with -Record.' }
if ($Only -and -not $Download) { Exit-Usage '-Only goes with -Download.' }
if ($State -and ($Download -or $Record)) { Exit-Usage '-State replaces GitHub: nothing can be downloaded with it.' }
if ($LocalDir -and -not (Test-Path -LiteralPath $LocalDir -PathType Container)) {
    Exit-Usage "-LocalDir: no such folder: $LocalDir"
}

# SHA-256 of a file, lower case. Not Get-FileHash: it is in a script module, which Windows PowerShell 5.1 cannot
# load when it is started from PowerShell 7 (eng\check_package_licenses.ps1 met that).
function Get-Sha256([string]$Path) {
    $stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).ProviderPath)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
        finally { $sha.Dispose() }
    }
    finally { $stream.Dispose() }
}

# The list: "<tag> <commit>" starts a release, an indented "<sha256>  <file name>" is one of its files, and a line
# that starts with # is a comment. Returns the releases in the list's order; exits 2 on a line that is none of these.
function Read-HashList([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        Write-Host "no such list: $Path" -ForegroundColor Red
        exit 2
    }
    $releases = New-Object System.Collections.Generic.List[object]
    $current = $null
    $number = 0
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        $number++
        if ($line -match '^\s*(#.*)?$') { continue }
        if ($line -match '^(\S+) ([0-9a-f]{40})$') {
            $current = [pscustomobject]@{ Tag = $Matches[1]; Commit = $Matches[2]; Assets = [ordered]@{} }
            if ($releases | Where-Object { $_.Tag -ceq $current.Tag }) {
                Write-Host "${Path}:$number lists $($current.Tag) twice" -ForegroundColor Red
                exit 2
            }
            $releases.Add($current)
            continue
        }
        if ($current -and $line -match '^\s+([0-9a-f]{64})  (\S.*)$') {
            if ($current.Assets.Contains($Matches[2])) {
                Write-Host "${Path}:$number lists $($Matches[2]) twice" -ForegroundColor Red
                exit 2
            }
            $current.Assets[$Matches[2]] = $Matches[1]
            continue
        }
        Write-Host "${Path}:$number is neither a release, a file nor a comment: $line" -ForegroundColor Red
        exit 2
    }
    return , $releases.ToArray()
}

# The published releases as GitHub has them now: tag, the commit the tag names, and each file's name and digest
# ('' when GitHub recorded none).
function Get-GitHubState([string]$Repo) {
    # One field is a release, three are one of its files (@tsv writes a missing digest as nothing). No string
    # literal in the query: Windows PowerShell 5.1 drops the double quotes of an argument it passes to a program.
    $query = '.[] | select(.draft | not) | .tag_name as $t | ([$t], (.assets[] | [$t, .name, .digest])) | @tsv'
    $lines = & gh api "repos/$Repo/releases?per_page=100" --paginate --jq $query
    if ($LASTEXITCODE -ne 0) { throw "gh could not list the releases of $Repo" }
    # A tag's own line names the tag object when the tag is annotated; the line ending ^{} names its commit.
    $refs = & git ls-remote --tags "https://github.com/$Repo.git"
    if ($LASTEXITCODE -ne 0) { throw "git could not list the tags of $Repo" }
    $commits = @{}
    foreach ($ref in $refs) {
        if ($ref -match '^([0-9a-f]{40})\s+refs/tags/(.+?)(\^\{\})?$') {
            if ($Matches[3] -or -not $commits.ContainsKey($Matches[2])) { $commits[$Matches[2]] = $Matches[1] }
        }
    }
    $byTag = [ordered]@{}
    foreach ($line in $lines) {
        $part = $line -split "`t"
        if ($part.Count -eq 1) {
            $byTag[$part[0]] = [pscustomobject]@{
                Tag = $part[0]; Commit = [string]$commits[$part[0]]; Assets = [ordered]@{}
            }
        }
        else {
            $byTag[$part[0]].Assets[$part[1]] = ([string]$part[2]) -replace '^sha256:', ''
        }
    }
    return , @($byTag.Values)
}

function Read-StateFile([string]$Path) {
    $found = New-Object System.Collections.Generic.List[object]
    # Into a variable first: 5.1's ConvertFrom-Json sends an array down the pipeline as ONE object, and @( ) around
    # the pipeline would then hold the array, not its releases.
    $parsed = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    foreach ($release in $parsed) {
        $assets = [ordered]@{}
        foreach ($asset in $release.assets) { if ($asset) { $assets[$asset.name] = [string]$asset.sha256 } }
        $found.Add([pscustomobject]@{ Tag = $release.tag; Commit = [string]$release.commit; Assets = $assets })
    }
    return , $found.ToArray()
}

# Downloads one release's files into a new folder and returns it; the caller removes it.
function Get-ReleaseFile([string]$Repo, [string]$Tag) {
    $folder = Join-Path ([IO.Path]::GetTempPath()) ('tmdq-release-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    & gh release download $Tag --repo $Repo --dir $folder | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Remove-Item -LiteralPath $folder -Recurse -Force
        throw "gh could not download the files of $Tag"
    }
    return $folder
}

# ---- -Record: add one published release to the list -------------------------------------------------------------
if ($Record) {
    $listed = Read-HashList $List
    if ($listed | Where-Object { $_.Tag -ceq $Record }) { Exit-Usage "$Record is already in the list." }
    # Into a variable first: the function returns its array whole, and a pipeline would hand Where-Object the array.
    $published = Get-GitHubState $Repo
    $release = $published | Where-Object { $_.Tag -ceq $Record }
    if (-not $release) { Exit-Usage "GitHub has no published release $Record." }
    if ($release.Commit -notmatch '^[0-9a-f]{40}$') { throw "GitHub has no tag $Record" }
    if ($release.Assets.Count -eq 0) { throw "$Record has no files: there is nothing to record" }

    $problems = @()
    $entry = @("$Record $($release.Commit)")
    $folder = Get-ReleaseFile $Repo $Record
    try {
        foreach ($name in ($release.Assets.Keys | Sort-Object)) {
            $file = Join-Path $folder $name
            if (-not (Test-Path -LiteralPath $file)) { $problems += "${name}: was not downloaded"; continue }
            $hash = Get-Sha256 $file
            if ($release.Assets[$name] -and $release.Assets[$name] -ne $hash) {
                $problems += "${name}: the download is $hash and GitHub records $($release.Assets[$name])"
            }
            if ($LocalDir) {
                $local = Join-Path $LocalDir $name
                if (-not (Test-Path -LiteralPath $local)) { $problems += "${name}: not in $LocalDir" }
                elseif ((Get-Sha256 $local) -ne $hash) {
                    $problems += "${name}: the download is not the file in $LocalDir"
                }
            }
            $entry += "  $hash  $name"
        }
    }
    finally { Remove-Item -LiteralPath $folder -Recurse -Force }
    if ($problems) {
        Write-Host "FAIL: $Record was not recorded." -ForegroundColor Red
        $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
        exit 1
    }

    # Newest first: the release goes above the first one, below the comment at the top.
    $lines = [IO.File]::ReadAllLines($List)
    $at = 0
    while ($at -lt $lines.Length -and $lines[$at] -match '^\s*(#.*)?$') { $at++ }
    $before = @(); if ($at -gt 0) { $before = $lines[0..($at - 1)] }
    $after = @(); if ($at -lt $lines.Length) { $after = @('') + $lines[$at..($lines.Length - 1)] }
    [IO.File]::WriteAllLines($List, [string[]]($before + $entry + $after))
    $checked = 'GitHub''s record'; if ($LocalDir) { $checked += " and the files in $LocalDir" }
    Write-Host "Recorded $Record ($($release.Assets.Count) files, checked against $checked)." -ForegroundColor Green
    exit 0
}

# ---- the check ------------------------------------------------------------------------------------------------
$listed = Read-HashList $List
if ($listed.Count -eq 0) {
    Write-Host "FAIL: cannot verify: $List lists no release." -ForegroundColor Red
    exit 1
}
if ($State) { $found = Read-StateFile $State } else { $found = Get-GitHubState $Repo }
if ($found.Count -eq 0) {
    Write-Host 'FAIL: cannot verify: no published release was read.' -ForegroundColor Red
    exit 1
}
foreach ($tag in @($Only)) {
    if ($tag -and -not ($listed | Where-Object { $_.Tag -ceq $tag })) { Exit-Usage "-Only: $tag is not in the list." }
}

$problems = New-Object System.Collections.Generic.List[string]
$files = 0
foreach ($release in $found) {
    if (-not ($listed | Where-Object { $_.Tag -ceq $release.Tag })) {
        $problems.Add("$($release.Tag): a published release that is not in the list")
    }
}
foreach ($want in $listed) {
    $have = $found | Where-Object { $_.Tag -ceq $want.Tag }
    if (-not $have) { $problems.Add("$($want.Tag): the release is gone"); continue }
    if ($have.Commit -ne $want.Commit) {
        $now = $have.Commit; if (-not $now) { $now = 'no commit (the tag is gone)' }
        $problems.Add("$($want.Tag): the tag names $now, and the list says $($want.Commit)")
    }
    foreach ($name in $have.Assets.Keys) {
        if (-not $want.Assets.Contains($name)) { $problems.Add("$($want.Tag): $name is not in the list") }
    }
    foreach ($name in $want.Assets.Keys) {
        if (-not $have.Assets.Contains($name)) { $problems.Add("$($want.Tag): $name is gone"); continue }
        $files++
        $digest = $have.Assets[$name]
        if (-not $digest) {
            # Without a digest only a download can tell; with -Download the loop below does.
            if (-not $Download) { $problems.Add("$($want.Tag): $name has no digest on GitHub (run -Download)") }
        }
        elseif ($digest -ne $want.Assets[$name]) {
            $problems.Add("$($want.Tag): $name is $digest on GitHub, and the list says $($want.Assets[$name])")
        }
    }
}

$downloaded = 0
if ($Download) {
    foreach ($want in $listed) {
        if ($Only -and $Only -cnotcontains $want.Tag) { continue }
        if (-not ($found | Where-Object { $_.Tag -ceq $want.Tag })) { continue }
        Write-Host "Downloading $($want.Tag) ..."
        $folder = Get-ReleaseFile $Repo $want.Tag
        try {
            foreach ($name in $want.Assets.Keys) {
                $file = Join-Path $folder $name
                if (-not (Test-Path -LiteralPath $file)) { continue }   # "is gone" above has said so
                $hash = Get-Sha256 $file
                $downloaded++
                if ($hash -ne $want.Assets[$name]) {
                    $problems.Add("$($want.Tag): $name downloads as $hash, and the list says $($want.Assets[$name])")
                }
            }
        }
        finally { Remove-Item -LiteralPath $folder -Recurse -Force }
    }
    if ($downloaded -eq 0) { $problems.Add('cannot verify: -Download downloaded no file') }
}

if ($problems.Count -gt 0) {
    Write-Host "FAIL: the published releases are not what $([IO.Path]::GetFileName($List)) records:" `
        -ForegroundColor Red
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host 'If a release was just published, record it: -Record <tag> -LocalDir deploy. Otherwise find out what'
    Write-Host 'changed before trusting any file on the release page.'
    exit 1
}
$how = 'GitHub''s digests'; if ($Download) { $how += ", $downloaded files downloaded and hashed" }
Write-Host "PASS: $($listed.Count) releases, $files files and every tag match the list ($how)." -ForegroundColor Green
exit 0
