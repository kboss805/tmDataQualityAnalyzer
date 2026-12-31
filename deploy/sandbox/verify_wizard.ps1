# =============================================================================
# verify_wizard.ps1 - the MSI's wizard, clicked through as a person does, on a clean machine.
#
# Runs INSIDE Windows Sandbox, launched by
#   run_sandbox_test.ps1 -Wizard [-Setup <setup.msi>]
# with two packages in C:\tmdqa, an older and a newer version of the product. verify_install.ps1 drives msiexec
# silently, and a silent install never shows a page: v4.0.1's wizard left v4.0.0 installed beside it, and no check could
# see that. Windows Installer looks for an older version before the wizard's first page, so before "just for me" or
# "everyone" is chosen, and does not look again.
#
# Each case installs the older package silently for one scope, runs the newer one's wizard, and counts what is left.
# The pages are read and clicked through UI Automation (Windows' own, signed: Smart App Control would block a helper
# compiled here). A picture of every page goes to the output folder.
# Do not run it on a developer machine: it installs and uninstalls the product.
#
# ASCII only, written for Windows PowerShell 5.1 (what Sandbox has).
# =============================================================================

$ErrorActionPreference = 'Continue'
$IN = 'C:\tmdqa'
$OUT = 'C:\tmdqa-out'
$lines = @()
$fails = 0
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
$A = [System.Windows.Automation.AutomationElement]
$Children = [System.Windows.Automation.TreeScope]::Children
$Descendants = [System.Windows.Automation.TreeScope]::Descendants
$Everything = [System.Windows.Automation.Condition]::TrueCondition
# UI Automation calls every control of a Windows Installer page a Pane, with none of a button's or a check box's own
# actions, so they are told apart by window style and clicked by message. The two calls are Windows Forms' own, reached
# by reflection: a P/Invoke of ours would be compiled here.
$forms = [System.Windows.Forms.Control].Assembly.GetType('System.Windows.Forms.UnsafeNativeMethods')
$static = [Reflection.BindingFlags]'Static, Public, NonPublic'
$Ref = [System.Runtime.InteropServices.HandleRef]
$sendCall = $forms.GetMethod('SendMessage', $static, $null, @($Ref, [int], [int], [int]), $null)
$postCall = $forms.GetMethod('PostMessage', $static, $null, @($Ref, [int], [int], [int]), $null)
$styleCall = $forms.GetMethod('GetWindowLong', $static, $null, @($Ref, [int]), $null)
$BM_GETCHECK = 0xF0
$BM_CLICK = 0xF5
$upgradeCode = '{BF4625DD-B2DC-444C-8D14-0D0F79DC3407}'

function Say($text) {
    $script:lines += $text
    Write-Host $text
    Add-Content -Path (Join-Path $OUT 'progress.txt') -Value $text -ErrorAction SilentlyContinue
}
function Check($name, $ok, $detail) {
    $tail = if ($detail) { " - $detail" } else { '' }
    if ($ok) { Say "  PASS  $name$tail" } else { Say "  FAIL  $name$tail"; $script:fails++ }
}

# --- What is installed, by Windows Installer's own record: "4.0.1 me" or "4.0.1 everyone", one a product. ---
function Get-Copy {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    @(foreach ($product in $installer.RelatedProducts($upgradeCode)) {
        $who = if ($installer.ProductInfo($product, 'AssignmentType') -eq '1') { 'everyone' } else { 'me' }
        '{0} {1}' -f $installer.ProductInfo($product, 'VersionString'), $who
    }) | Sort-Object
}
function Clear-Copy {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    foreach ($product in @($installer.RelatedProducts($upgradeCode))) {
        Start-Process msiexec.exe -ArgumentList '/x', $product, '/qn', '/norestart' -Wait
    }
    $left = @(Get-Copy)
    if ($left.Count) { Say "  ... still installed after the clean-up: $($left -join '; ')" }
}
function Install-Silently($Msi, [string]$Scope, [string[]]$More = @()) {
    $property = if ($Scope -eq 'me') { 'MSIINSTALLPERUSER=1' } else { 'ALLUSERS=1' }
    $p = Start-Process msiexec.exe -PassThru -ArgumentList (
        @('/i', "`"$($Msi.FullName)`"", $property, '/qn', '/norestart') + $More)
    $null = $p.Handle
    while (-not $p.WaitForExit(20000)) { Say '  ... installing the older version' }
}

# --- The wizard's pages. ---
function Get-Page {
    # The wizard's top-level window (a page is a new window, so it is looked up every time), or nothing.
    foreach ($window in $A::RootElement.FindAll($Children, $Everything)) {
        $isPage = $window.Current.ClassName -eq 'MsiDialogCloseClass'
        if ($isPage -and -not $window.Current.IsOffscreen) { return $window }
    }
}
function Get-Ref($Control) {
    return [Activator]::CreateInstance($Ref, @($null, [IntPtr]$Control.Current.NativeWindowHandle))
}
function Get-Kind($Control) {
    # Button, CheckBox, RadioButton (the window class Button, by its style), or the window class itself.
    if ($Control.Current.ClassName -ne 'Button') { return $Control.Current.ClassName }
    $style = [long]$styleCall.Invoke($null, @((Get-Ref $Control), -16)) -band 0xF
    switch ($style) {
        { $_ -in 2, 3, 5, 6 } { return 'CheckBox' }
        { $_ -in 4, 9 } { return 'RadioButton' }
        7 { return 'GroupBox' }
        default { return 'Button' }
    }
}
function Test-Checked($Control) {
    return [long]$sendCall.Invoke($null, @((Get-Ref $Control), $BM_GETCHECK, 0, 0)) -eq 1
}
function Push-Control($Control) {
    # Posted, not sent: a click that opens another page would hold the call until that page is closed.
    $null = $postCall.Invoke($null, @((Get-Ref $Control), $BM_CLICK, 0, 0))
}
function Get-Control([string]$Name, [string]$Kind) {
    $page = Get-Page
    if (-not $page) { return }
    foreach ($control in $page.FindAll($Descendants, $Everything)) {
        try {
            if (($control.Current.Name -replace '&', '') -like $Name -and -not $control.Current.IsOffscreen -and
                (-not $Kind -or (Get-Kind $control) -eq $Kind)) {
                return $control
            }
        } catch { continue }   # the page changed while it was being read
    }
}
function Wait-Control([string]$Name, [string]$Kind, [int]$Seconds = 60) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    $beat = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        if ((Get-Date) -gt $beat) { Say "  ... waiting for '$Name'"; $beat = (Get-Date).AddSeconds(20) }
        $control = Get-Control $Name $Kind
        if ($control -and $control.Current.IsEnabled) { return $control }
        Start-Sleep -Milliseconds 300
    }
}
function Save-Picture([string]$Name) {
    Start-Sleep -Milliseconds 400
    $page = Get-Page
    if (-not $page) { return }
    try {
        $r = $page.Current.BoundingRectangle
        $bitmap = New-Object System.Drawing.Bitmap ([int]$r.Width), ([int]$r.Height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $OUT "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
    } catch { Say "  ... no picture of ${Name}: $($_.Exception.Message)" }
}
function Push-Button([string]$Name, [int]$Seconds = 60) {
    $button = Wait-Control $Name 'Button' $Seconds
    if (-not $button) { Say "  ... no button '$Name'"; return $false }
    Push-Control $button
    return $true
}
function Test-Chosen([string]$Name) {
    $radio = Wait-Control $Name 'RadioButton' 10
    if (-not $radio) { return $false }
    return Test-Checked $radio
}
function Select-Choice([string]$Name) {
    $radio = Wait-Control $Name 'RadioButton' 10
    if (-not $radio) { Say "  ... no choice '$Name'"; return }
    Push-Control $radio
}
function Show-Page([string]$Label) {
    # Every control's kind and words, for the log: what a person would have in front of them.
    $page = Get-Page
    if (-not $page) { Say "  [$Label] no page"; return }
    foreach ($control in $page.FindAll($Descendants, $Everything)) {
        $words = [string]$control.Current.Name
        if (-not $words -or $control.Current.IsOffscreen) { continue }
        $type = Get-Kind $control
        Say ('  [{0}] {1}: {2}' -f $Label, $type,
             $words.Substring(0, [Math]::Min(150, $words.Length)))
    }
}

function Open-Wizard($Msi, [string]$Label) {
    $script:wizard = Start-Process msiexec.exe -PassThru -ArgumentList (
        '/i', "`"$($Msi.FullName)`"", '/l*v', "`"$(Join-Path $OUT "$Label.log")`"")
    $null = $script:wizard.Handle
    $accept = Wait-Control '*accept the terms*' 'CheckBox' 300
    if (-not $accept) { Say '  ... the first page did not open'; Show-Page $Label; return $false }
    Push-Control $accept
    return $true
}
function Complete-Wizard([string]$Label) {
    # The Finish page, without starting the application; then the process's exit.
    $finish = Wait-Control 'Finish' 'Button' 600
    Save-Picture "$Label-finish"
    if (-not $finish) { Show-Page $Label; Say '  ... no Finish page'; return $false }
    $launch = Get-Control 'Launch*' 'CheckBox'
    if ($launch -and (Test-Checked $launch)) { Push-Control $launch; Start-Sleep -Milliseconds 500 }
    $null = Push-Button 'Finish'
    return $script:wizard.WaitForExit(60000)
}
Say 'tmDataQualityAnalyzer wizard test'
Say ('time    : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
$local = 'C:\tmdqa-local'
New-Item -ItemType Directory -Force -Path $local | Out-Null
$msis = @(Get-ChildItem (Join-Path $IN 'tmDataQualityAnalyzer-v*_setup.msi') |
          Sort-Object { [version]($_.Name -replace '^.*-v(\d+\.\d+\.\d+)_.*$', '$1') } |
          ForEach-Object { Copy-Item $_.FullName $local; Get-Item (Join-Path $local $_.Name) })
# The oldest is the copy to replace (a released MSI, say); the wizard is that of the two newest, the same if two.
$old = $msis[0]; $new = $msis[$msis.Count - 1]; $middle = $msis[$msis.Count - 2]
$vNew = $new.Name -replace '^.*-v(\d+\.\d+\.\d+)_.*$', '$1'
$vMiddle = $middle.Name -replace '^.*-v(\d+\.\d+\.\d+)_.*$', '$1'
Say "older: $($old.Name)  middle: $($middle.Name)  newer: $($new.Name)"

$mine = 'Just for me*'
$everyone = 'Everyone who uses this computer*'
$appMine = Join-Path $env:LOCALAPPDATA 'Programs\tmDataQualityAnalyzer'
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'tmDataQualityAnalyzer.lnk'

Say ''
Say '[1] A machine with no copy'
Clear-Copy
if (Open-Wizard $middle 'fresh') {
    Save-Picture '1-first-page'
    Show-Page '1'
    Check '"Just for me" and "Everyone" are both on the first page' (
        [bool](Get-Control $mine 'RadioButton') -and [bool](Get-Control $everyone 'RadioButton')) ''
    Check '"Just for me" is chosen' (Test-Chosen $mine) ''
    Check 'nothing is said about an installed copy' (
        -not (Get-Control '*already installed*') -and -not (Get-Control '*will be replaced*')) ''
    $null = Push-Button 'Install'
    Check 'the wizard finished' (Complete-Wizard '1') ''
}
Check 'one copy, just for me' ((@(Get-Copy) -join '; ') -eq "$vMiddle me") (@(Get-Copy) -join '; ')
Check 'in the user''s own folder' (Test-Path (Join-Path $appMine 'tmDataQualityAnalyzer.exe')) $appMine
Clear-Copy

foreach ($case in @{ Scope = 'me'; Mine = $mine; Other = $everyone; Warning = 'Your own copy is already installed*' },
                  @{ Scope = 'everyone'; Mine = $everyone; Other = $mine; Warning = 'A copy for everyone*' }) {
    $scope = $case.Scope
    Say ''
    Say "[2 $scope] The newer version over a copy for $scope"
    Install-Silently $old $scope @('DESKTOPSHORTCUT=1')
    Say "  before: $(@(Get-Copy) -join '; ')"
    if (Open-Wizard $new "over-$scope") {
        Check 'the installed copy''s choice is already chosen' (Test-Chosen $case.Mine) ''
        Check 'the page says the installed version will be replaced' ([bool](Get-Control '*will be replaced*')) ''
        Save-Picture "2-$scope-first-page"
        Select-Choice $case.Other
        Start-Sleep -Seconds 1
        Check 'the other choice warns of a second copy' (
            [bool](Get-Control $case.Warning) -and -not (Get-Control '*will be replaced*')) ''
        Save-Picture "2-$scope-other-choice"
        # Through Options with the other choice and back: what that set up must not be left behind.
        $null = Push-Button 'Options*'
        $null = Wait-Control 'Change*' 'Button' 20
        $null = Push-Button 'Back'
        $null = Wait-Control $case.Mine 'RadioButton' 20
        Select-Choice $case.Mine
        Start-Sleep -Seconds 1
        Check 'and the warning goes with it' (-not (Get-Control $case.Warning)) ''
        $null = Push-Button 'Install'
        Check 'the wizard finished' (Complete-Wizard "2-$scope") ''
    }
    Check 'the older version was replaced: one copy' ((@(Get-Copy) -join '; ') -eq "$vNew $scope") (
        @(Get-Copy) -join '; ')
    $link = if ($scope -eq 'me') { $desktopLink } else { 'C:\Users\Public\Desktop\tmDataQualityAnalyzer.lnk' }
    Check 'the desktop shortcut the older copy had is kept' (Test-Path $link) $link
    if ($scope -eq 'me') {
        Say ''
        Say '[3] The older version over a newer one'
        if (Open-Wizard $middle 'downgrade') {
            $null = Push-Button 'Install' 10
            $null = Wait-Control 'OK' 'Button' 200
            Save-Picture '3-refused'
            $null = Push-Button 'OK' 5
            $null = Push-Button 'Finish' 30
            $null = $script:wizard.WaitForExit(60000)
        }
        Check 'refused: the newer one is still the only copy' ((@(Get-Copy) -join '; ') -eq "$vNew me") (
            @(Get-Copy) -join '; ')
    }
    Clear-Copy
}

Say ''
Say '[4] Without administrator rights, through Options'
Install-Silently $old 'me'
$log = Join-Path $OUT 'not-elevated.log'
# No -Wait: it waits for what runas starts too, which is the wizard this has to click through.
Start-Process runas.exe -ArgumentList '/trustlevel:0x20000', "`"msiexec.exe /i $($new.FullName) /l*v $log`""
$accept = Wait-Control '*accept the terms*' 'CheckBox' 300
if ($accept) {
    Push-Control $accept
    Check 'both choices are there' (
        [bool](Get-Control $mine 'RadioButton') -and [bool](Get-Control $everyone 'RadioButton')) ''
    $null = Push-Button 'Options*'
    Start-Sleep -Seconds 1
    Save-Picture '4-folder'
    $null = Push-Button 'Next*'
    Start-Sleep -Seconds 1
    Save-Picture '4-features'
    $null = Push-Button 'Install'
    $finish = Wait-Control 'Finish' 'Button' 600
    Save-Picture '4-finish'
    # The launch box is left checked here: the application must start from the user's own folder.
    $null = Push-Button 'Finish'
    Start-Sleep -Seconds 12
    $running = @(Get-Process tmDataQualityAnalyzer -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
    Check 'the wizard finished' ([bool]$finish) ''
    Check 'Launch started the application from the user''s folder' (
        ($running.Count -eq 1) -and ($running[0] -like "$appMine\*")) ($running -join '; ')
    Get-Process tmDataQualityAnalyzer -ErrorAction SilentlyContinue | Stop-Process -Force
}
Check 'the older version was replaced: one copy' ((@(Get-Copy) -join '; ') -eq "$vNew me") (@(Get-Copy) -join '; ')
Clear-Copy

Say ''
Say $(if ($fails) { "RESULT: $fails CHECK(S) FAILED" } else { 'RESULT: ALL CHECKS PASSED' })
$lines | Out-File -FilePath (Join-Path $OUT 'results.txt') -Encoding ASCII
# Nothing to read in the window that is not in the output folder, and a Sandbox left open refuses the next run.
Start-Sleep -Seconds 3
Stop-Computer -Force
