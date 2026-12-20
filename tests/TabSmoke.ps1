param(
    [Parameter(Mandatory)][string]$App,
    [Parameter(Mandatory)][string]$FixtureDir
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class AstraWindowTest {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr owner);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
'@
$appPath = (Resolve-Path -LiteralPath $App).ProviderPath
$dir = Join-Path ([IO.Path]::GetTempPath()) ('AstraPDF-tabs-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory((Join-Path $dir 'copies'))
$a = Join-Path $dir 'reading notes.pdf'
$b = Join-Path $dir '习题.pdf'
$c = Join-Path $dir 'copies\reading notes.pdf'
$d = Join-Path $dir 'copies\more pages.pdf'
$extra = Join-Path $dir 'copies\extra.pdf'
Copy-Item -LiteralPath (Join-Path $FixtureDir 'navigation.pdf') -Destination $a
foreach ($file in $b,$c,$d,$extra) {
    Copy-Item -LiteralPath (Join-Path $FixtureDir 'original.pdf') -Destination $file
}
$process = $null
$clients = @()
$root = [Windows.Automation.AutomationElement]::RootElement
function Launch([string[]]$paths) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $appPath
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $dir
    $info.EnvironmentVariables['ASTRAPDF_SETTINGS_DIR'] = Join-Path $dir 'settings'
    $info.Arguments = (($paths | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    [Diagnostics.Process]::Start($info)
}
function Wait-For([scriptblock]$condition,[string]$label) {
    $limit = [DateTime]::UtcNow.AddSeconds(12)
    do {
        if ($process.HasExited) { throw "Unexpected exit during $label" }
        try { if (& $condition) { return } } catch [Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 90
    } while ([DateTime]::UtcNow -lt $limit)
    $focus = [Windows.Automation.AutomationElement]::FocusedElement
    throw "Timeout waiting for $label (window '$($script:window.Current.Name)', focus '$($focus.Current.Name)' / '$($focus.Current.AutomationId)', PID $($focus.Current.ProcessId) vs $($process.Id))"
}
function Top-Level {
    $root.FindAll('Children', [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
}
function Shells { Top-Level | Where-Object { $_.Current.ClassName -eq 'Window' } }
function Id($window,[string]$id) {
    $window.FindFirst('Descendants', [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $id))
}
function Popup-Item([string]$id) {
    foreach ($win in (Top-Level)) {
        $item = Id $win $id
        if ($item) { return $item }
    }
}
function Click($element) { $element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Count-Is([int]$count) {
    Wait-For {
        $shells = @(Shells)
        if ($shells.Count -ne 1 -or (Hwnd $shells[0]) -ne (Hwnd $window)) { return $false }
        $tabs = Id $window 'DocumentTabs'
        if (!$tabs) { return $false }
        $items = $tabs.FindAll('Children',[Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        return $items.Count -eq $count
    } "$count tabs in the original top-level window"
}
function View([int]$n) {
    $pane = [ref]$null
    Wait-For { $pane.Value = Id $script:window "DocumentView$n"; $pane.Value } "document pane $n"
    return $pane.Value
}
function Tab([int]$n) { Id $window "DocumentTab$n" }
function Tab-Is([int]$n) {
    Wait-For { (Tab $n).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected } "selected tab $n"
}
function Select-Tab([int]$n) {
    (Tab $n).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Tab-Is $n
}
function Radio-Select($element) { $element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select() }
function Radio-Is($element) { $element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected }
function Value($window,[string]$id) {
    (Id $window $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Page-Is($window,[int]$number) { Wait-For { (Value $window 'PageNumber') -eq "$number" } "page $number" }
function Total-Is($window,[int]$number) { Wait-For { (Id $window 'PageTotal').Current.Name -eq "/ $number" } "$number pages" }
function Hwnd($window) { [IntPtr]$window.Current.NativeWindowHandle }
function Active($window) { [AstraWindowTest]::GetForegroundWindow() -eq (Hwnd $window) }
function Focus-Reader($view) {
    [void][AstraWindowTest]::SetForegroundWindow((Hwnd $window))
    $reader = Id $view 'Scroller'
    $reader.SetFocus()
    Wait-For { (Active $window) -and $reader.Equals([Windows.Automation.AutomationElement]::FocusedElement) } 'foreground reader'
}
function Keys($window,[string]$keys) {
    if (!(Active $window)) { throw "Lost keyboard focus before $keys" }
    [Windows.Forms.SendKeys]::SendWait($keys)
}
function Popup($window) {
    $handle = [AstraWindowTest]::GetLastActivePopup((Hwnd $window))
    if ($handle -eq [IntPtr]::Zero -or $handle -eq (Hwnd $window)) { return }
    $dialog = [Windows.Automation.AutomationElement]::FromHandle($handle)
    if ($dialog.Current.ProcessId -eq $process.Id) { return $dialog }
}
function Dialog-Command($window,[int]$command) {
    Wait-For { Popup $window } 'owned dialog'
    $dialog = Popup $window
    $button = Id $dialog "$command"
    if (!$button -or ![AstraWindowTest]::PostMessageW((Hwnd $button),0x00F5,[IntPtr]::Zero,[IntPtr]::Zero)) {
        throw "Could not press dialog button $command in $($dialog.Current.Name)"
    }
}
function Open-Menu($view) {
    Click (Id $view 'WindowsButton')
    Wait-For { Popup-Item 'SwitchDocument1' } 'window menu'
}
function Forward([string[]]$paths) {
    $client = Launch $paths
    $script:clients += $client
    if (!$client.WaitForExit(9000) -or $client.ExitCode -ne 0) { throw 'New launch did not forward to the running instance' }
}
try {
    $process = Launch @($a,$b)
    Wait-For { $process.Refresh(); $process.MainWindowHandle -ne 0 } 'main window'
    $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    Count-Is 2
    Tab-Is 2
    Total-Is (View 2) 3
    Wait-For { Radio-Is (Id (View 2) 'ContinuousButton') } 'second tab opens in continuous layout'
    Select-Tab 1
    $first = View 1
    Total-Is $first 14
    Wait-For { Radio-Is (Id $first 'ContinuousButton') } 'first tab opens in continuous layout'
    Radio-Select (Id $first 'SinglePageButton')
    Focus-Reader $first
    Keys $window '8'
    Wait-For { (Id $first 'Status').Current.Name -like '*8*' } 'page-number prefix in the first tab'
    Keys $window 'g'
    Page-Is $first 8
    (Id $first 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 8')
    Radio-Select (Id $first 'PagesMode')
    Keys $window '^{TAB}'
    Tab-Is 2
    $second = View 2
    Wait-For { Radio-Is (Id $second 'ContinuousButton') } 'a layout change stays in the first tab'
    Focus-Reader $second
    Keys $window 'dd'
    Total-Is $second 2
    Keys $window '^+{TAB}'
    Tab-Is 1
    Page-Is $first 8
    if ((Value $first 'SearchBox') -ne 'Page 8' -or (Id $first 'UndoButton').Current.IsEnabled -or
        !(Radio-Is (Id $first 'PagesMode'))) { throw 'Reading or editing state leaked between tabs' }

    Open-Menu $first
    if (!(Popup-Item 'SwitchDocument2').Current.Name.Contains('(unsaved)')) { throw 'Missing unsaved document indicator' }
    Click (Popup-Item 'SwitchDocument2')
    Tab-Is 2
    Open-Menu (View 2)
    Click (Popup-Item 'TileDocuments')
    Wait-For {
        $right = (View 1).Current.BoundingRectangle
        $left = (View 2).Current.BoundingRectangle
        $left.Width -gt 150 -and $right.Width -gt 150 -and [Math]::Abs($left.Top - $right.Top) -lt 12 -and
            [Math]::Abs($left.Right - $right.Left) -lt 24
    } 'both document panes side by side inside one window'
    Count-Is 2
    Radio-Select (Id (View 2) 'TwoPageButton')
    Wait-For { (Radio-Is (Id (View 2) 'TwoPageButton')) -and (Radio-Is (Id (View 1) 'SinglePageButton')) } 'independent page layouts'
    Click (Id (View 1) 'FullScreenButton')
    Wait-For {
        $reader = (Id (View 1) 'Scroller').Current.BoundingRectangle
        [Math]::Abs($reader.Width - $window.Current.BoundingRectangle.Width) -lt 3
    } 'full-screen button on the other pane expands the requested PDF'
    Focus-Reader (View 1)
    Keys $window '{ESC}'
    Wait-For {
        $right = (View 1).Current.BoundingRectangle
        $left = (View 2).Current.BoundingRectangle
        $left.Width -gt 150 -and [Math]::Abs($left.Right - $right.Left) -lt 24 -and (Radio-Is (Id (View 2) 'TwoPageButton'))
    } 'Esc restores comparison with both layouts intact'
    Radio-Select (Id (View 2) 'SinglePageButton')
    Focus-Reader (View 1)
    Tab-Is 1
    Keys $window 'j'
    Page-Is (View 1) 9
    Total-Is (View 2) 2
    if (!(Radio-Is (Id (View 2) 'ReadMode'))) { throw 'Changing the first document mode deselected the second' }
    Open-Menu (View 1)
    Click (Popup-Item 'EndComparison')
    Wait-For { (View 1).Current.BoundingRectangle.Width -gt $window.Current.BoundingRectangle.Width * 0.8 } 'single-document view'
    Write-Output 'Verified tab switching, independent reading/editing state and comparison within one top-level window.'

    $before = (Get-FileHash -LiteralPath $a).Hash
    Select-Tab 2
    Focus-Reader (View 2)
    Keys $window 'u'
    Total-Is (View 2) 3
    Keys $window 'dd'
    Total-Is (View 2) 2
    [IO.File]::SetLastWriteTimeUtc($b, [IO.File]::GetLastWriteTimeUtc($b).AddMinutes(3))
    Keys $window '^s'
    Wait-For { (Id (View 2) 'SaveAsButton').Current.IsEnabled -and !(Id (View 2) 'SaveButton').Current.IsEnabled } 'current tab saved'
    if ((Get-FileHash -LiteralPath $a).Hash -ne $before) { throw 'Saving the second tab changed the first file' }
    Forward @('reading notes.pdf')
    Count-Is 2
    Tab-Is 1
    Focus-Reader (View 1)
    Keys $window '^o'
    Wait-For { Popup $window } 'multi-select Open dialog'
    $dialog = Popup $window
    Wait-For { Active $dialog } 'foreground Open dialog'
    Keys $dialog '%n'
    Keys $dialog ('^a"{0}" "{1}"' -f $c,$d)
    Keys $dialog '{ENTER}'
    Count-Is 4
    Forward @('copies\extra.pdf',$a)
    Count-Is 5
    Tab-Is 1
    Open-Menu (View 1)
    $name1 = (Popup-Item 'SwitchDocument1').Current.Name
    $name3 = (Popup-Item 'SwitchDocument3').Current.Name
    if ($name1 -eq $name3 -or $name3 -ne 'reading notes.pdf — copies' -or (Tab 3).Current.Name -ne $name3) {
        throw 'Same-name files need distinct folder labels on the tabs and in the menu'
    }
    Click (Popup-Item 'SwitchDocument4')
    Tab-Is 4
    Write-Output 'Verified multi-select Open, shell launches, and duplicate names/paths with five tabs and one taskbar window.'

    Select-Tab 1
    Focus-Reader (View 1)
    Keys $window 'dd'
    Total-Is (View 1) 13
    Select-Tab 3
    Focus-Reader (View 3)
    Keys $window 'dd'
    Total-Is (View 3) 2
    # The title-bar close command must ask about each dirty file. Cancelling at
    # the second prompt must leave both documents available with their edits.
    if (!$process.CloseMainWindow()) { throw 'Could not request application close' }
    Wait-For { Popup $window } 'first unsaved document'
    $firstPrompt = Hwnd (Popup $window)
    Dialog-Command $window 7
    Wait-For { $prompt = Popup $window; $prompt -and (Hwnd $prompt) -ne $firstPrompt -and $prompt.Current.Name -eq 'Unsaved changes' } 'second unsaved document'
    Dialog-Command $window 2
    Wait-For { $window.Current.IsEnabled } 'return after cancelling application close'
    Count-Is 5
    Select-Tab 1
    Total-Is (View 1) 13
    Select-Tab 3
    Total-Is (View 3) 2

    Select-Tab 2
    Click (Id $window 'CloseTab1')
    Dialog-Command $window 2
    Wait-For { $window.Current.IsEnabled } 'cancel individual tab close'
    Count-Is 5
    Select-Tab 1
    Focus-Reader (View 1)
    Keys $window '^w'
    Dialog-Command $window 7
    Count-Is 4
    if ((Get-FileHash -LiteralPath $a).Hash -ne $before) { throw 'Discarding a change wrote to the file' }
    Select-Tab 2
    Focus-Reader (View 2)
    Keys $window 'u'
    Total-Is (View 2) 3
    Select-Tab 1
    Total-Is (View 1) 2
    $picker = Id (View 1) 'LanguagePicker'
    $combo = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $combo.Expand()
    $chinese = $picker.FindFirst('Descendants', [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::NameProperty,'简体中文'))
    Radio-Select $chinese
    if ($combo.Current.ExpandCollapseState -eq 'Expanded') { $combo.Collapse() }
    Select-Tab 4
    Wait-For { (Id (View 4) 'Open').Current.Name -eq '打开' } 'shared language across tabs'
    foreach ($n in 4,3,2) {
        Click (Id $window "CloseTab$n")
        Count-Is ($n - 1)
    }
    Focus-Reader (View 1)
    Keys $window '^w'
    if (!$process.WaitForExit(8000) -or $process.ExitCode -ne 0) { throw 'Closing the last tab did not exit normally' }
    Write-Output 'Verified per-tab saves and undo, close buttons, close-all cancellation, language and last-tab shutdown.'
} finally {
    foreach ($p in @($process) + $clients) {
        if ($p) { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() }; $p.Dispose() }
    }
    Remove-Item -LiteralPath $dir -Recurse -Force
}
