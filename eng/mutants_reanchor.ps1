<#
.SYNOPSIS
    Re-anchors each kept mutant whose old text is still in its file but re-indented, and names every other mutant whose
    old text is not in its file exactly once, for you to re-anchor by hand.

.DESCRIPTION
    A kept mutant (eng\mutants\*.json) names exact text, so a change that re-indents that text, or moves it, leaves the
    mutant matching nothing, and the managed suite (RepoFilesTests) names it: re-anchor it in the change that moved the
    text. A re-indent can do that to dozens at once (#316 re-anchored 28 by hand, 21 of them re-indents, and this script
    makes those 21 byte for byte as #316 did), and those this script re-anchors: the same text, found once in the
    mutant's file, with the same line breaks, where only the spaces and tabs differ. The mutant's edit is carried onto
    the text found: what it keeps of old takes the spacing the file has now, and the lines it adds move as far as the
    lines around them moved (as written, when those moved unevenly). A mutant that deletes its text deletes the text
    found.

    It does nothing cleverer, on purpose. A search for the closest text was tried and dropped: tried on the lists before
    #437 (a fold of duplicated code), it placed 1 of the 21 mutants that needed it, on a line of the same shape in
    another method, where the mutant would have tested other code than it says and still been caught; the rest had
    their mutated text rewritten, which only the author can mutate again. So every other mutant that needs it is
    named, with the reason, and left: its old text in the file more than once (which one it meant is the author's), or
    not in it even with its spacing changed (the code was rewritten, or moved to another file).

    Without -Apply it only prints what it would do: the list, the id, then the old and the new text before and after.
    With -Apply it writes each one into its list in place: only the mutant's "old" and "new" change, every other byte
    of the list stays, so a list is never reformatted. Then run those mutants again (eng\mutate.ps1 -List <list> -Only
    <ids>, which the script prints): moved text can need its test moved too.

    Exit code: 0 when every mutant's old text is in its file exactly once, or is re-anchored; 1 when some mutant is left
    for you; 2 for a bad invocation.

    Works under Windows PowerShell 5.1 and PowerShell 7.

    Usage:
        powershell -ExecutionPolicy Bypass -File eng\mutants_reanchor.ps1 [-List <list.json>,...] [-Apply]
    -List defaults to every list in eng\mutants. -Root names another tree (the tests' fixtures); it defaults to this
    repository.
#>
param(
    [string[]]$List = @(),
    [switch]$Apply,
    [string]$Root = ''
)
$ErrorActionPreference = 'Stop'

if (-not $Root) { $Root = Join-Path $PSScriptRoot '..' }
if (-not (Test-Path $Root)) { Write-Host "no tree at $Root" -ForegroundColor Red; exit 2 }
$Root = (Resolve-Path $Root).Path
$List = @($List | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($List.Count -eq 0) {
    $List = @(Get-ChildItem (Join-Path $Root 'eng\mutants') -Filter '*.json' -ErrorAction SilentlyContinue |
              ForEach-Object { $_.FullName })
}
if ($List.Count -eq 0) { Write-Host "no mutant lists under $Root\eng\mutants" -ForegroundColor Red; exit 2 }

$utf8 = New-Object System.Text.UTF8Encoding($false)

# Non-overlapping occurrences, as eng\mutate.ps1 counts them.
function Get-OccurrenceCount([string]$text, [string]$part) {
    return ([regex]::Matches($text, [regex]::Escape($part))).Count
}

# The old text found once in the file's text with only its spaces and tabs changed: @{ Text; Runs } where Runs pairs
# each run of the old text (whitespace or not) with its start in the old text and in the text found; or $null.
function Find-Reindented([string]$text, [string]$old) {
    if ($old.Trim().Length -eq 0) { return $null }
    $runs = @([regex]::Matches($old, '\s+|\S+') | ForEach-Object { $_ })
    $pattern = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt $runs.Count; $i++) {
        $run = $runs[$i].Value
        if (-not [char]::IsWhiteSpace($run[0])) { [void]$pattern.Append('(' + [regex]::Escape($run) + ')'); continue }
        # The same line breaks, any spaces and tabs around them, but none before the first break at the start (the line
        # before's) or after the last at the end (the line after's); a run with no break may be any run of spaces (none
        # at an end).
        $breaks = ([regex]::Matches($run, "`n")).Count
        if ($breaks -gt 0) {
            $lead = $(if ($i -eq 0) { '' } else { '[ \t]*' })
            $tail = $(if ($i -eq $runs.Count - 1) { '\n' } else { '\n[ \t]*' })
            [void]$pattern.Append('(' + $lead + ('\n[ \t]*' * ($breaks - 1)) + $tail + ')')
        }
        elseif ($i -eq 0 -or $i -eq $runs.Count - 1) { [void]$pattern.Append('([ \t]*)') }
        else { [void]$pattern.Append('([ \t]+)') }
    }
    $found = [regex]::Matches($text, $pattern.ToString())
    if ($found.Count -eq 0) { return $null }
    if ($found.Count -gt 1) { return @{ Times = $found.Count } }
    $pairs = @()
    $shifts = New-Object 'System.Collections.Generic.HashSet[int]'
    for ($i = 0; $i -lt $runs.Count; $i++) {
        $group = $found[0].Groups[$i + 1]
        $pairs += @{ Old = $runs[$i].Index; OldLength = $runs[$i].Length; Found = $group.Index - $found[0].Index;
                     FoundLength = $group.Length }
        # How far each line after a break moved: the spaces after the run's last break, now less then.
        $oldRun = $runs[$i].Value
        if ($oldRun.Contains("`n") -and $group.Value.Contains("`n") -and -not ($i -eq $runs.Count - 1)) {
            [void]$shifts.Add(($group.Value.Length - $group.Value.LastIndexOf("`n")) -
                              ($oldRun.Length - $oldRun.LastIndexOf("`n")))
        }
    }
    # The lines moved alike (a re-indent): what a mutant adds on a new line moves with them. Moved unlike: as written.
    $shift = 0
    if ($shifts.Count -eq 1) { foreach ($value in $shifts) { $shift = $value } }
    return @{ Text = $found[0].Value; Runs = $pairs; Shift = $shift }
}

# Text a mutant adds, its lines after a break moved by the re-indent's spaces (taken off as far as there are spaces).
function Move-AddedText([string]$added, [int]$shift) {
    if ($shift -eq 0 -or -not $added.Contains("`n")) { return $added }
    $lines = $added -split "`n", 0, 'SimpleMatch'
    for ($i = 1; $i -lt $lines.Count; $i++) {
        if ($shift -gt 0) { $lines[$i] = (' ' * $shift) + $lines[$i] }
        else {
            $take = 0
            while ($take -lt -$shift -and $take -lt $lines[$i].Length -and $lines[$i][$take] -eq ' ') { $take++ }
            $lines[$i] = $lines[$i].Substring($take)
        }
    }
    return $lines -join "`n"
}

# A place in the old text, as the same place in the text found: within a word the same character; within whitespace its
# start, or its end once past it.
function Get-FoundPosition($match, [int]$at) {
    foreach ($pair in $match.Runs) {
        if ($at -lt $pair.Old -or $at -ge $pair.Old + $pair.OldLength) { continue }
        $offset = $at - $pair.Old
        if ($pair.FoundLength -eq $pair.OldLength -or $offset -eq 0) {
            return $pair.Found + [Math]::Min($offset, $pair.FoundLength)
        }
        return $pair.Found + $pair.FoundLength
    }
    return $match.Text.Length
}

# The mutant's edit carried onto the text found: what it keeps of old as the file has it now, what it adds as written.
function Get-Carried([string]$old, [string]$replacement, $match) {
    if ($replacement.Length -eq 0) { return '' }
    $p = 0
    while ($p -lt $old.Length -and $p -lt $replacement.Length -and $old[$p] -eq $replacement[$p]) { $p++ }
    $s = 0
    while ($s -lt $old.Length - $p -and $s -lt $replacement.Length - $p -and
           $old[$old.Length - 1 - $s] -eq $replacement[$replacement.Length - 1 - $s]) { $s++ }
    $from = Get-FoundPosition $match $p
    $to = Get-FoundPosition $match ($old.Length - $s)
    if ($to -lt $from) { $to = $from }
    $added = Move-AddedText ($replacement.Substring($p, $replacement.Length - $p - $s)) $match.Shift
    return $match.Text.Substring(0, $from) + $added + $match.Text.Substring($to)
}

# What to do with one mutant: $null when its old text is in its file once, @{ Old; New } to re-anchor it, @{ Reason } to
# leave it.
function Get-Proposal($mutant) {
    $relative = [string]$mutant.file
    $path = Join-Path $Root $relative
    if (-not (Test-Path $path)) { return @{ Reason = "its file $relative is gone" } }
    $old = ([string]$mutant.old) -replace "`r`n", "`n"
    $replacement = ([string]$mutant.new) -replace "`r`n", "`n"
    $text = ([IO.File]::ReadAllText($path, $utf8)) -replace "`r`n", "`n"
    $count = Get-OccurrenceCount $text $old
    if ($count -eq 1) { return $null }
    if ($count -gt 1) { return @{ Reason = "its old text is in $relative $count times: widen it to the one it means" } }
    $match = Find-Reindented $text $old
    if ($null -eq $match) {
        return @{ Reason = "its old text is not in $relative, even with its spacing changed: " +
                           "the code was rewritten or moved" }
    }
    if ($match.Times) {
        return @{ Reason = "its old text is in $relative $($match.Times) times with its spacing changed: " +
                           "widen it to the one it means" }
    }
    $carried = Get-Carried $old $replacement $match
    if ($carried -eq $match.Text) {
        return @{ Reason = "carried onto the re-indented text it would change nothing: write it again" }
    }
    return @{ Old = $match.Text; New = $carried }
}

# A string as a JSON literal the way the lists write them: quotes, backslashes and control characters escaped, the rest
# as it is (ConvertTo-Json would escape < and > as well, and the lists would churn).
function ConvertTo-JsonLiteral([string]$value) {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    foreach ($ch in $value.ToCharArray()) {
        switch ($ch) {
            '"' { [void]$sb.Append('\"') }
            '\' { [void]$sb.Append('\\') }
            "`n" { [void]$sb.Append('\n') }
            "`r" { [void]$sb.Append('\r') }
            "`t" { [void]$sb.Append('\t') }
            default {
                if ([int]$ch -lt 0x20) { [void]$sb.Append(('\u{0:x4}' -f [int]$ch)) } else { [void]$sb.Append($ch) }
            }
        }
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

# Where a key's string value is in a list's text, between two places: @{ Start; End } of the literal, quotes included.
function Find-JsonString([string]$text, [string]$key, [int]$from, [int]$to) {
    $m = [regex]::new('"' + [regex]::Escape($key) + '"\s*:\s*"').Match($text, $from, $to - $from)
    if (-not $m.Success) { return $null }
    $start = $m.Index + $m.Length - 1
    $i = $start + 1
    while ($i -lt $text.Length) {
        if ($text[$i] -eq '\') { $i += 2; continue }
        if ($text[$i] -eq '"') { return @{ Start = $start; End = $i + 1 } }
        $i++
    }
    return $null
}

# ---- each list --------------------------------------------------------------------------------------------------
$left = 0; $proposed = 0; $rerun = [ordered]@{}
foreach ($listPath in $List) {
    if (-not (Test-Path $listPath)) { Write-Host "no list at $listPath" -ForegroundColor Red; exit 2 }
    $listPath = (Resolve-Path $listPath).Path
    $name = Split-Path $listPath -Leaf
    $bytes = [IO.File]::ReadAllBytes($listPath)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $listText = $utf8.GetString($bytes)
    if ($bom) { $listText = $listText.Substring(1) }
    try { $spec = $listText | ConvertFrom-Json }
    catch { Write-Host "$name is not JSON: $($_.Exception.Message)" -ForegroundColor Red; exit 2 }

    $edits = @()
    foreach ($mutant in @($spec.mutants)) {
        $proposal = Get-Proposal $mutant
        if ($null -eq $proposal) { continue }
        if ($proposal.Reason) {
            $left++
            Write-Host ("{0} {1}: LEFT FOR YOU - {2}" -f $name, $mutant.id, $proposal.Reason) -ForegroundColor Yellow
            continue
        }
        # The mutant's object in the text: from its id to the next id.
        $idMatch = [regex]::new('"id"\s*:\s*' +
                                [regex]::Escape((ConvertTo-JsonLiteral ([string]$mutant.id)))).Match($listText)
        $next = $null; $oldAt = $null; $newAt = $null
        if ($idMatch.Success) {
            $next = [regex]::new('"id"\s*:').Match($listText, $idMatch.Index + $idMatch.Length)
            $objectStart = $listText.LastIndexOf('{', $idMatch.Index)
            $objectEnd = $(if ($next.Success) { $next.Index } else { $listText.Length })
            $oldAt = Find-JsonString $listText 'old' $objectStart $objectEnd
            $newAt = Find-JsonString $listText 'new' $objectStart $objectEnd
        }
        if ($null -eq $oldAt -or $null -eq $newAt) {
            $left++
            Write-Host ("{0} {1}: LEFT FOR YOU - its entry is not written as this script reads one" -f $name,
                        $mutant.id) -ForegroundColor Yellow
            continue
        }
        $proposed++
        Write-Host ("{0} {1}: re-indented" -f $name, $mutant.id) -ForegroundColor Cyan
        Write-Host "  old:  $(ConvertTo-JsonLiteral ([string]$mutant.old))"
        Write-Host "    ->  $(ConvertTo-JsonLiteral $proposal.Old)"
        Write-Host "  new:  $(ConvertTo-JsonLiteral ([string]$mutant.new))"
        Write-Host "    ->  $(ConvertTo-JsonLiteral $proposal.New)"
        if (-not $rerun.Contains($listPath)) { $rerun[$listPath] = @() }
        $rerun[$listPath] += [string]$mutant.id
        $edits += @{ Start = $oldAt.Start; End = $oldAt.End; Text = (ConvertTo-JsonLiteral $proposal.Old) }
        $edits += @{ Start = $newAt.Start; End = $newAt.End; Text = (ConvertTo-JsonLiteral $proposal.New) }
    }

    if ($Apply -and $edits.Count -gt 0) {
        foreach ($edit in @($edits | Sort-Object { $_.Start } -Descending)) {
            $listText = $listText.Substring(0, $edit.Start) + $edit.Text + $listText.Substring($edit.End)
        }
        try { $null = $listText | ConvertFrom-Json }
        catch { Write-Host "$name would no longer be JSON; nothing written to it" -ForegroundColor Red; exit 2 }
        $out = $utf8.GetBytes($listText)
        if ($bom) { $out = [byte[]](0xEF, 0xBB, 0xBF) + $out }
        [IO.File]::WriteAllBytes($listPath, $out)
        Write-Host "  written to $name" -ForegroundColor Green
    }
}

# ---- the end ----------------------------------------------------------------------------------------------------
Write-Host ''
if ($proposed -eq 0 -and $left -eq 0) {
    Write-Host 'Every kept mutant still names text that is in its file exactly once.'; exit 0
}
Write-Host ("{0} re-indented{1}, {2} left for you." -f $proposed,
            $(if ($Apply) { ' and written' } else { ' (run with -Apply to write them)' }), $left)
foreach ($listPath in $rerun.Keys) {
    $relative = $listPath
    if ($listPath.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) {
        $relative = $listPath.Substring($Root.Length).TrimStart('\')
    }
    Write-Host ("  then: powershell -ExecutionPolicy Bypass -File eng\mutate.ps1 -List {0} -Only {1}" -f $relative,
                ($rerun[$listPath] -join ','))
}
if ($left -gt 0) { exit 1 }
exit 0
