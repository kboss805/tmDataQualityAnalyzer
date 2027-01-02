# common.ps1 - what the eng and deploy scripts share, dot-sourced: . (Join-Path $PSScriptRoot 'common.ps1')
#
# Each piece used to be copied into every script that needed it (the msbuild-and-check block in two, the version read in
# two, the target framework in six); a fix to one copy missed the others. Works under Windows PowerShell 5.1 and 7.
# KEEP THIS FILE PURE ASCII (see eng\env.ps1: 5.1 reads a file without a BOM as Windows-1252).

# The .NET target framework of the projects, which names the folder a built test exe or deps file is in.
$TargetFramework = 'net10.0'

# The imports tmdq_core.dll and the native test exe may have: the C runtime, KERNEL32, WS2_32, USER32. An allow-list
# rather than a list of what must be absent, so ANY new dependency is noticed and has to be added here on purpose.
$ImportAllowList = '^(KERNEL32|WS2_32|USER32|VCRUNTIME140D?(_1D?)?|MSVCP140D?|ucrtbased|' +
                   'api-ms-win-crt-[a-z0-9-]+-l\d+-\d+-\d+)\.dll$'

# The thumbprint of the project's code-signing certificate (Certum Open Source; public): what the package script signs
# with and what a published release must be signed with. SIGN_CERT_SHA1 names another one, after a renewal for instance.
function Get-ProjectCertSha1 {
    if ($env:SIGN_CERT_SHA1) { return $env:SIGN_CERT_SHA1 }
    return '1DCBF23B52067A8D52E9C517345EA77B9D926669'
}

# A file's SHA-256 in lower-case hex. Not Get-FileHash: it comes from a script module, which Windows PowerShell 5.1
# cannot load inside a build started from PowerShell 7.
function Get-Sha256([string]$Path) {
    $stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).ProviderPath)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
        finally { $sha.Dispose() }
    }
    finally { $stream.Dispose() }
}

# The built test exe of a .NET test project ('TmDq.Core.Tests' or 'TmDq.App.Tests') in a configuration.
function Get-TestExePath([string]$Root, [string]$Project, [string]$Configuration) {
    return Join-Path $Root "tests\$Project\bin\$Configuration\$TargetFramework\$Project.exe"
}

# The Visual Studio versions the native build may use, as a vswhere range: TMDQ_VS_RANGE when it is set, else Visual
# Studio 2022 (17.x, MSVC v143), what releases and CI build with. eng\env.ps1 asks vswhere for the same range.
function Get-PinnedVsRange {
    if ($env:TMDQ_VS_RANGE) { return $env:TMDQ_VS_RANGE }
    return '[17.0,18.0)'
}

# Whether a Visual Studio version ("17.0", as VisualStudioVersion has it) is inside a vswhere range: "[17.0,18.0)" (a
# bracket includes its bound, a parenthesis excludes it, an empty bound is open) or a bare version, which is a minimum.
# Throws on a range it cannot read, so a mistyped TMDQ_VS_RANGE fails rather than passing everything.
function ConvertTo-VsVersion([string]$Text) {
    $t = $Text.Trim()
    if ($t -notmatch '\.') { $t += '.0' }   # [version] needs a minor number: "18" is 18.0
    return [version]$t
}
function Test-VsVersionInRange([string]$Version, [string]$Range) {
    $v = ConvertTo-VsVersion $Version
    $r = $Range.Trim()
    if ($r -match '^\d+(\.\d+)*$') { return $v -ge (ConvertTo-VsVersion $r) }
    $m = [regex]::Match($r, '^([\[\(])\s*(\d+(?:\.\d+)*)?\s*,\s*(\d+(?:\.\d+)*)?\s*([\]\)])$')
    if (-not $m.Success) {
        throw "cannot read the Visual Studio version range '$Range' (expected one like [17.0,18.0))"
    }
    if ($m.Groups[2].Success) {
        $low = ConvertTo-VsVersion $m.Groups[2].Value
        if ($m.Groups[1].Value -eq '[') { if ($v -lt $low) { return $false } } elseif ($v -le $low) { return $false }
    }
    if ($m.Groups[3].Success) {
        $high = ConvertTo-VsVersion $m.Groups[3].Value
        if ($m.Groups[4].Value -eq ']') { if ($v -gt $high) { return $false } } elseif ($v -ge $high) { return $false }
    }
    return $true
}

# Throws unless this shell's Visual Studio environment (VisualStudioVersion, which vcvars and every developer prompt
# set) is inside the pinned range. Every native project builds with $(DefaultPlatformToolset), the toolset of whichever
# Visual Studio runs msbuild, so a Visual Studio 2026 prompt would otherwise build with MSVC 14.5x and leave two
# compilers' objects in one tree, without a word.
function Assert-PinnedVisualStudio {
    $range = Get-PinnedVsRange
    if (-not $env:VisualStudioVersion) {
        throw "VisualStudioVersion is not set, so which Visual Studio this shell builds with is unknown " +
              "(the pin is $range). Use a plain shell (the scripts load Visual Studio 2022 through eng\env.ps1) " +
              "or a Visual Studio 2022 developer prompt."
    }
    if (-not (Test-VsVersionInRange $env:VisualStudioVersion $range)) {
        throw "this shell's Visual Studio is $env:VisualStudioVersion (VisualStudioVersion), outside the pinned " +
              "range $range. Use a plain shell (the scripts load the pinned Visual Studio through eng\env.ps1) or " +
              "a developer prompt of a Visual Studio in that range, or set TMDQ_VS_RANGE to choose another range " +
              "on purpose (then rebuild with -Rebuild)."
    }
}

# Puts msbuild and dumpbin on PATH: eng\env.ps1 (Visual Studio 2022's tools) is dot-sourced when msbuild is not
# already there or this shell names no Visual Studio, as in a plain shell rather than a developer prompt. Throws when
# either tool is still missing, or when the shell's Visual Studio is outside the pinned range (a Visual Studio 2026
# prompt).
function Initialize-MsvcEnvironment([string]$EngDir) {
    if (-not (Get-Command msbuild -ErrorAction SilentlyContinue) -or -not $env:VisualStudioVersion) {
        . (Join-Path $EngDir 'env.ps1') *> $null
    }
    if (-not (Get-Command msbuild -ErrorAction SilentlyContinue)) {
        throw 'msbuild not found (install the Visual Studio 2022 C++ build tools)'
    }
    if (-not (Get-Command dumpbin -ErrorAction SilentlyContinue)) {
        throw 'dumpbin not found (it ships with the MSVC tools; use a developer prompt or eng\env.ps1)'
    }
    Assert-PinnedVisualStudio
}

# Builds a native project with MSBuild for x64, teeing the output to a log, and throws unless it built, produced
# $Product, and had no compiler warning (the project's zero-warning rule).
function Invoke-MsbuildChecked([string]$Project, [string]$Configuration, [switch]$Rebuild, [string]$Log,
                               [string]$Product, [string[]]$Property = @()) {
    $target = if ($Rebuild) { '/t:Rebuild' } else { '/t:Build' }
    # Each 'Name=Value'; an empty list can arrive as $null, one empty element, which must add nothing.
    $extra = @($Property | Where-Object { $_ } | ForEach-Object { "/p:$_" })
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'   # 5.1 turns native stderr into a terminating error
    & msbuild $Project $target /m /nologo /v:minimal "/p:Configuration=$Configuration" /p:Platform=x64 @extra 2>&1 |
        Tee-Object -FilePath $Log | Out-Host
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($code -ne 0) { throw "msbuild failed ($code); see $Log" }
    if (-not (Test-Path $Product)) { throw "msbuild reported success but $Product was not produced" }

    $warnings = @(Select-String -Path $Log -Pattern 'warning [A-Z]+\d+')
    if ($warnings.Count -gt 0) {
        $warnings | Select-Object -First 10 | ForEach-Object { Write-Host "  $($_.Line)" }
        throw "$($warnings.Count) compiler warning(s); the build must be warning-clean"
    }
    Write-Host '  0 warnings'
}

# The DLLs a built PE file imports, as dumpbin /dependents lists them, one name each, trimmed. dumpbin must be on PATH
# (Initialize-MsvcEnvironment, or eng\env.ps1). The one reading of dumpbin's output: the core's build, the release
# check and the package's runtime copy all ask it.
function Get-PeImport([string]$File) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'   # 5.1 turns native stderr into a terminating error
    try {
        return @(& dumpbin /nologo /dependents $File 2>&1 | Where-Object { "$_" -match '^\s+\S+\.dll\s*$' } |
                 ForEach-Object { "$_".Trim() })
    }
    finally {
        $ErrorActionPreference = $previous
    }
}

# The DLLs a built PE file imports (Get-PeImport), and a throw if any is outside $ImportAllowList. Returns the list.
#   -Also: a pattern for the further imports one build may have (the sanitized native tests' AddressSanitizer runtime).
function Assert-ImportsAllowed([string]$File, [string]$Also = '') {
    $deps = @(Get-PeImport $File)
    if ($deps.Count -eq 0) { throw "dumpbin listed no imports; cannot verify $File" }
    $unexpected = @($deps | Where-Object { $_ -notmatch $ImportAllowList -and ($Also -eq '' -or $_ -notmatch $Also) })
    Write-Host '  imports:'
    $deps | ForEach-Object { Write-Host "    $_" }
    if ($unexpected.Count -gt 0) {
        throw "$(Split-Path $File -Leaf) imports something outside the allow-list: $($unexpected -join ', '). " +
              "If it is deliberate, add it to `$ImportAllowList in eng\common.ps1."
    }
    return $deps
}

# An executable built under AddressSanitizer (eng\test_native.ps1 -Sanitize, eng\fuzz.ps1): copies the sanitizer's
# runtime beside it, so it runs from any shell without PATH, and throws unless its imports are the allow-list's plus
# that runtime, and that runtime is among them: without it nothing was instrumented, and a pass would prove nothing.
# The runtime comes with the compiler (Initialize-MsvcEnvironment sets VCToolsInstallDir).
function Install-AsanRuntime([string]$Exe) {
    $asanDll = 'clang_rt.asan_dynamic-x86_64.dll'
    $runtime = Join-Path $env:VCToolsInstallDir "bin\Hostx64\x64\$asanDll"
    if (-not (Test-Path $runtime)) { throw "the AddressSanitizer runtime is not there: $runtime" }
    Copy-Item $runtime (Split-Path $Exe) -Force
    $deps = Assert-ImportsAllowed $Exe -Also ('^' + [regex]::Escape($asanDll) + '$')
    if ($deps -notcontains $asanDll) {
        throw "$(Split-Path $Exe -Leaf) does not import ${asanDll}: it was not instrumented"
    }
}

# The version, "Major.Minor.Patch", from the text of src\core\include\constants.h: AppVersion is its one source
# (eng\AppVersion.props reads the same three numbers). Throws when one is missing.
function Get-AppVersionFromHeader([string]$ConstantsText) {
    $parts = foreach ($k in 'Major', 'Minor', 'Patch') {
        $m = [regex]::Match($ConstantsText, "k$k\s*=\s*(\d+)")
        if (-not $m.Success) { throw "AppVersion::k$k not found in src\core\include\constants.h" }
        $m.Groups[1].Value
    }
    return $parts -join '.'
}

# --- The third-party packages a publish ships (gen_third_party_notices.ps1 and gen_sbom.ps1 read the same list). ---

# The folders the packages are in: the one named, or those the app's restore used (its obj\project.assets.json:
# the global packages folder, then any fallback folders), so a NuGet.config or NUGET_PACKAGES that moved it is followed.
function Get-PackageFolder([string]$Root, [string]$PackagesFolder) {
    if ($PackagesFolder) {
        $packageFolders = @($PackagesFolder)
    } else {
        $assetsFile = Join-Path $Root 'src\TmDq.App\obj\project.assets.json'
        if (-not (Test-Path -LiteralPath $assetsFile)) {
            throw "no assets file at $assetsFile (restore the app first, or pass -PackagesFolder)"
        }
        $assets = Get-Content -LiteralPath $assetsFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $packageFolders = @($assets.packageFolders.PSObject.Properties | ForEach-Object { $_.Name })
        if ($packageFolders.Count -eq 0) { throw "$assetsFile names no packages folder" }
    }
    return $packageFolders
}

# Every package or runtime pack with runtime or native files in the deps file's runtime target: what the publish's
# exe was compiled from or ships beside it. The app's own projects are not listed. Each: Id, Version, Type ('package'
# or 'runtimepack'), Files (how many), Sha512 (NuGet's "sha512-<base64>" of the package, empty for a runtime pack).
function Get-ShippedPackage([string]$DepsFile) {
    if (-not (Test-Path -LiteralPath $DepsFile)) { throw "no deps file at $DepsFile (publish the app first)" }
    $deps = Get-Content -LiteralPath $DepsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $target = $deps.targets.($deps.runtimeTarget.name)
    if (-not $target) { throw "$DepsFile has no runtime target '$($deps.runtimeTarget.name)'" }
    $shipped = New-Object System.Collections.Generic.List[object]
    foreach ($lib in $target.PSObject.Properties) {
        $files = @()
        foreach ($section in 'runtime', 'native') {
            if ($lib.Value.$section) { $files += @($lib.Value.$section.PSObject.Properties.Name) }
        }
        $files = @($files | Where-Object { $_ -match '\.(dll|exe)$' })
        if ($files.Count -eq 0) { continue }
        $info = $deps.libraries.($lib.Name)
        if ($info.type -notin 'package', 'runtimepack') { continue }   # the app's own projects
        $id, $version = $lib.Name -split '/', 2
        $id = $id -replace '^runtimepack\.', ''
        $shipped.Add([pscustomobject]@{
            Id = $id; Version = $version; Type = $info.type; Files = $files.Count; Sha512 = "$($info.sha512)"
        })
    }
    if ($shipped.Count -eq 0) { throw "$DepsFile lists no third-party files: is it the publish deps file?" }
    return ,$shipped.ToArray()
}

# The folder a package was restored into, the first of the folders that has it; throws naming it when none has.
function Find-PackageDirectory([object]$Package, [string[]]$Folders) {
    $relative = Join-Path $Package.Id.ToLowerInvariant() $Package.Version.ToLowerInvariant()
    $dir = $Folders | ForEach-Object { Join-Path $_ $relative } |
           Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $dir) {
        throw "$($Package.Id) $($Package.Version): not found under $($Folders -join '; ') (restore first)"
    }
    return $dir
}

# Throws when a test run skipped more than -Max tests (-1: not checked), or when its output has no count: a skip that
# grows without anyone deciding it is a test that stopped running. Reads doctest's and xunit's summary lines.
function Assert-MaxSkipped($Output, [int]$Max) {
    if ($Max -lt 0) { return }
    $summary = @($Output | Where-Object { "$_" -match 'test cases:|Total: ' }) | Select-Object -Last 1
    if ("$summary" -match '(\d+) skipped' -or "$summary" -match 'Skipped: (\d+)') {
        $skipped = [int]$Matches[1]
        if ($skipped -gt $Max) { throw "$skipped tests were skipped, more than the $Max allowed (-MaxSkipped)" }
        return
    }
    throw 'no count of skipped tests was found in the output (-MaxSkipped)'
}
