param(
    [Parameter(Mandatory)][string]$App,
    [Parameter(Mandatory)][string]$ThreePageFixture
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;
public static class AstraKeyboardTest {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr owner);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}

// Hold replacement of a private test PDF on NTFS until the reader has been exercised.
public sealed class AstraSaveGate : IDisposable {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize,
        IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

    readonly ManualResetEvent broken = new ManualResetEvent(false);
    SafeFileHandle file;
    IntPtr request;
    Timer deadline;
    bool pending;
    public bool ReleasedByTimeout { get; private set; }

    public AstraSaveGate(string path) {
        try {
            file = CreateFileW(path, 0x80000000 /* GENERIC_READ */, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x40000000 /* FILE_FLAG_OVERLAPPED */, IntPtr.Zero);
            if (file.IsInvalid) throw new Win32Exception();
            request = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = broken.SafeWaitHandle.DangerousGetHandle() }, request, false);
            uint returned;
            bool completed = DeviceIoControl(file, 0x90008 /* FSCTL_REQUEST_BATCH_OPLOCK */,
                IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, request);
            int error = Marshal.GetLastWin32Error();
            if (completed || error != 997 /* ERROR_IO_PENDING */) throw new IOException("Could not acquire the test file oplock: " + error);
            pending = true;
            // A synchronous UI regression may block SendWait/UI Automation. Always release the test file.
            deadline = new Timer(delegate { lock (this) {
                if (file != null) { ReleasedByTimeout = true; Dispose(); }
            } }, null, 20000, Timeout.Infinite);
        } catch { Dispose(); throw; }
    }
    public bool WaitForReplace() { return broken.WaitOne(10000); }
    public void Dispose() {
        lock (this) {
            if (file == null) return;
            if (deadline != null) deadline.Dispose();
            if (pending && !broken.WaitOne(0)) { CancelIoEx(file, request); broken.WaitOne(); }
            file.Dispose(); file = null; // Closing acknowledges the oplock break and allows the replace.
            if (request != IntPtr.Zero) Marshal.FreeHGlobal(request);
            broken.Dispose();
        }
    }
}
'@

$testDir = Join-Path ([IO.Path]::GetTempPath()) ('AstraPDF-ui-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testDir)
$copy = Join-Path $testDir '打开 UI test.pdf'
Copy-Item -LiteralPath $ThreePageFixture -Destination $copy
$appPath = (Resolve-Path -LiteralPath $App).ProviderPath
$assemblyName = [Reflection.AssemblyName]::GetAssemblyName($appPath).Name
$productName = [Diagnostics.FileVersionInfo]::GetVersionInfo($appPath).ProductName
if ($assemblyName -cne 'AstraPDF' -or $productName -cne 'AstraPDF') { throw "Unexpected release branding: $assemblyName / $productName" }
$process = $null
$window = $null

function Wait-Until([scriptblock]$check, [string]$label) {
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        if ($process.HasExited) { throw "Application exited during $label" }
        if (& $check) { return }
        Start-Sleep -Milliseconds 80
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timeout during $label"
}
function Launch([string]$document) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $appPath
    $start.WorkingDirectory = Split-Path -Parent $start.FileName
    $start.UseShellExecute = $false
    # This override is inherited only by the test process and its own children.
    $start.EnvironmentVariables['ASTRAPDF_SETTINGS_DIR'] = Join-Path $testDir 'settings'
    if ($document) { $start.Arguments = '"' + $document + '"' }
    $script:process = [Diagnostics.Process]::Start($start)
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne 0 } 'startup'
    $script:window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
}
function Close-App {
    [void]$process.CloseMainWindow()
    if (!$process.WaitForExit(5000) -or $process.ExitCode -ne 0) { throw 'Application did not close normally' }
    $process.Dispose()
    $script:process = $null
}
function Element([string]$property, [string]$value) {
    $key = if ($property -eq 'Id') { [Windows.Automation.AutomationElement]::AutomationIdProperty } else { [Windows.Automation.AutomationElement]::NameProperty }
    $condition = [Windows.Automation.PropertyCondition]::new($key, $value)
    return $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}
function Click([string]$property, [string]$value) {
    $button = Element $property $value
    if (!$button) { throw "Button not found: $value" }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Select-Item($element) {
    $element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Layout-Selected([string]$id) {
    (Element Id $id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
}
function Expect-Name([string]$id, [string]$name) {
    Wait-Until { (Element Id $id).Current.Name -ceq $name } "$id to display $name"
}
function Language([string]$name) {
    $picker = Element Id 'LanguagePicker'
    $combo = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $combo.Expand()
    $option = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
    Wait-Until { $picker.FindFirst('Descendants', $option) } "language option $name"
    Select-Item ($picker.FindFirst('Descendants', $option))
    if ($combo.Current.ExpandCollapseState -eq 'Expanded') { $combo.Collapse() }
}
function Page-Count([int]$count) { Expect-Name 'PageTotal' ("/ " + $count) }
function Value($id) { (Element Id $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Page([int]$number) { Wait-Until { (Value 'PageNumber') -eq "$number" } "navigation to page $number" }
function Focus-On($element) {
    [void][AstraKeyboardTest]::SetForegroundWindow($process.MainWindowHandle)
    $element.SetFocus()
    Wait-Until { [Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -eq $process.Id -and
        [AstraKeyboardTest]::GetForegroundWindow() -eq $process.MainWindowHandle } 'keyboard focus on the test window'
}
function Keys([string]$keys) {
    if ([AstraKeyboardTest]::GetForegroundWindow() -ne $process.MainWindowHandle) { throw 'Test window lost keyboard focus' }
    [Windows.Forms.SendKeys]::SendWait($keys)
}
function File-Dialog([string]$title) {
    $owner = [IntPtr]$window.Current.NativeWindowHandle
    $hwnd = [AstraKeyboardTest]::GetLastActivePopup($owner)
    if ($hwnd -eq [IntPtr]::Zero -or $hwnd -eq $owner) { return }
    $dialog = [Windows.Automation.AutomationElement]::FromHandle($hwnd)
    if ($dialog.Current.ProcessId -eq $process.Id -and $dialog.Current.Name -eq $title) { return $dialog }
}
function Answer-FileDialog([string]$title, [string]$id) {
    Wait-Until { File-Dialog $title } "$title dialog"
    $button = (File-Dialog $title).FindFirst('Descendants', [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $id))
    if (!$button) { throw "Could not find button $id on $title" }
    $hwnd = [IntPtr]$button.Current.NativeWindowHandle
    if ($hwnd -eq [IntPtr]::Zero -or ![AstraKeyboardTest]::PostMessageW($hwnd, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw "Could not press button $id on $title"
    }
}
function Check-SourceChanges([string]$fixture) {
    $path = Join-Path $testDir 'external-changes.pdf'
    Copy-Item -LiteralPath $fixture -Destination $path
    Launch $path
    Page-Count 3
    Focus-On (Element Id 'Scroller')
    Keys 'dd'
    Page-Count 2
    [IO.File]::SetLastWriteTimeUtc($path, [IO.File]::GetLastWriteTimeUtc($path).AddMinutes(2))
    Click Id 'SaveButton'
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and !(Element Id 'SaveButton').Current.IsEnabled } 'save after timestamp-only change'
    Click Id 'UndoButton'
    Page-Count 3
    Click Id 'SaveButton'
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and !(Element Id 'SaveButton').Current.IsEnabled } 'second save without an external change'

    Focus-On (Element Id 'Scroller')
    Keys 'dd'
    Page-Count 2
    $stamp = [IO.File]::GetLastWriteTimeUtc($path)
    $bytes = [IO.File]::ReadAllBytes($path)
    $at = [Text.Encoding]::ASCII.GetString($bytes).IndexOf('(ALPHA)')
    if ($at -lt 0) { throw 'The undo-save did not restore the original PDF fixture.' }
    $bytes[$at + 1] = [byte][char]'O'
    [IO.File]::WriteAllBytes($path, $bytes)
    [IO.File]::SetLastWriteTimeUtc($path, $stamp)
    $external = (Get-FileHash -LiteralPath $path).Hash
    Click Id 'SaveButton'
    Answer-FileDialog 'File changed' '7' # Native IDNO
    Wait-Until { (Element Id 'SaveButton').Current.IsEnabled -and $window.Current.IsEnabled } 'resume after declining overwrite'
    if ((Get-FileHash -LiteralPath $path).Hash -ne $external) { throw 'Declining overwrote the external version.' }
    Page-Count 2

    $moved = $path + '.moved'
    [IO.File]::Move($path, $moved)
    Click Id 'SaveButton'
    Answer-FileDialog 'File not found' '7'
    Wait-Until { (Element Id 'SaveButton').Current.IsEnabled -and $window.Current.IsEnabled } 'resume after declining to recreate the file'
    if ([IO.File]::Exists($path)) { throw 'Declining recreated the missing source.' }
    [IO.File]::Move($moved, $path)
    Click Id 'SaveButton'
    Answer-FileDialog 'File changed' '6' # Native IDYES
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and !(Element Id 'SaveButton').Current.IsEnabled } 'save after confirming an overwrite'
    Close-App
    Launch $path
    Page-Count 2
    Close-App
    Write-Output 'Verified timestamp-only changes, same-size external edits, missing files, and both overwrite decisions.'
}
function Check-ContinuousReading {
    $thumbs = Element Id 'ThumbList'
    $selected = $thumbs.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
    $first = $selected.Current.GetSelection()[0]
    Focus-On $first
    Keys 'l'
    Wait-Until { [Windows.Automation.AutomationElement]::FocusedElement.Current.AutomationId -eq 'Scroller' } 'L to focus the reader'
    $scroll = (Element Id 'Scroller').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    Wait-Until { $scroll.Current.VerticallyScrollable } 'a continuous document scroll range'
    $origin = $scroll.Current.VerticalScrollPercent
    Keys 'j'
    Wait-Until { $scroll.Current.VerticalScrollPercent -gt $origin } 'J to scroll within the first page'
    Page 1
    Wait-Until {
        $nextPage = Element Id 'ReadingPage2'
        if (!$nextPage) { return $false }
        $viewport = (Element Id 'Scroller').Current.BoundingRectangle
        $firstPage = (Element Id 'PageImage').Current.BoundingRectangle
        $secondPage = $nextPage.Current.BoundingRectangle
        $firstPage.Bottom -gt $viewport.Top -and $firstPage.Bottom -lt $secondPage.Top -and
            $secondPage.Top -lt $viewport.Bottom -and $secondPage.Bottom -gt $viewport.Bottom
    } 'the bottom of page 1 and the top of page 2 on screen together'
    Keys 'k'
    Wait-Until { [Math]::Abs($scroll.Current.VerticalScrollPercent - $origin) -lt 0.1 } 'K to return to the same position'
    foreach ($next in '2', '1', '2') {
        $key = if ($next -eq '2') { 'j' } else { 'k' }
        for ($i = 0; $i -lt 60 -and (Value 'PageNumber') -ne $next; $i++) { Keys $key }
        Page ([int]$next)
    }
    Keys 'dd'
    Page-Count 2
    Keys 'u'
    Page-Count 3
    Page 2
    Keys 'h'
    Wait-Until {
        $focus = [Windows.Automation.AutomationElement]::FocusedElement
        $item = $selected.Current.GetSelection()[0]
        $item -and $focus -and ($focus.Equals($item) -or $focus.Equals($thumbs))
    } 'H to focus the current thumbnail'
    Page 2
    Keys 'j'
    Page 3
    Keys 'k'
    Page 2
    Keys 'gg'
    Page 1
}
function Check-ReaderLayouts {
    Expect-Name 'SinglePageButton' '单页视图'
    Expect-Name 'TwoPageButton' '双页视图'
    Expect-Name 'ContinuousButton' '连续阅读'
    Expect-Name 'FullScreenButton' '全屏阅读'
    Wait-Until { Layout-Selected 'SinglePageButton' } 'single page after H'
    Select-Item (Element Id 'TwoPageButton')
    $viewer = Element Id 'Scroller'
    $scroll = $viewer.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    Wait-Until {
        $neighbor = Element Id 'ReadingPage2'
        if (!$neighbor) { return $false }
        $first = (Element Id 'PageImage').Current.BoundingRectangle
        $second = $neighbor.Current.BoundingRectangle
        $bounds = $viewer.Current.BoundingRectangle
        $first.Width -gt 0 -and $second.Width -gt 0 -and $first.Right -lt $second.Left -and
            $first.Left -ge $bounds.Left -and $second.Right -le $bounds.Right
    } 'two visible, separate pages'
    Focus-On $viewer
    Keys 'j'
    Page 3
    Wait-Until { !(Element Id 'ReadingPage2') } 'unpaired final page'
    Keys 'k'
    Page 1
    Keys '2g'
    Page 2
    Wait-Until { (Element Id 'ReadingPage1').Current.BoundingRectangle.Right -lt
        (Element Id 'PageImage').Current.BoundingRectangle.Left } 'right page activated by number'
    Keys 'l'
    Wait-Until { (Layout-Selected 'ContinuousButton') -and $scroll.Current.VerticallyScrollable } 'L selects continuous icon'
    Keys 'h'
    Wait-Until { Layout-Selected 'TwoPageButton' } 'H restores two pages'
    Select-Item (Element Id 'ContinuousButton')
    Wait-Until { $scroll.Current.VerticallyScrollable } 'continuous icon enables scrolling'
    Select-Item (Element Id 'SinglePageButton')
    Wait-Until { !$scroll.Current.VerticallyScrollable } 'single page fits'
    Focus-On $viewer
    Keys 'gg'
    Page 1
    $original = $viewer.Current.BoundingRectangle
    Click Id 'FullScreenButton'
    Wait-Until {
        $screen = $window.Current.BoundingRectangle
        $bounds = $viewer.Current.BoundingRectangle
        [Math]::Abs($screen.Width - $bounds.Width) -lt 3 -and [Math]::Abs($screen.Height - $bounds.Height) -lt 3
    } 'full-screen document without toolbars or sidebar'
    Keys 'dd{RIGHT}{ESC}'
    Page 2
    Page-Count 3
    Wait-Until { [Math]::Abs($viewer.Current.BoundingRectangle.Width - $original.Width) -lt 3 -and
        [Math]::Abs($viewer.Current.BoundingRectangle.Height - $original.Height) -lt 3 } 'Esc restores original view'
    Keys '{F11}'
    Wait-Until { $viewer.Current.BoundingRectangle.Width -gt $original.Width } 'F11 opens full-screen reading'
    Keys '{LEFT}{F11}'
    Page 1
    Wait-Until { [Math]::Abs($viewer.Current.BoundingRectangle.Width - $original.Width) -lt 3 } 'F11 toggles back'
    Keys '^{ADD 6}'
    Wait-Until { $scroll.Current.HorizontallyScrollable } 'zoom to horizontal overflow'
    if ([Windows.Forms.SystemInformation]::MouseWheelScrollLines -ne 0) {
        $rect = $viewer.Current.BoundingRectangle
        $x = [int]($rect.Left + $rect.Width / 2)
        $y = [int]($rect.Top + $rect.Height / 2)
        $pos = [IntPtr](($y -shl 16) -bor ($x -band 65535))
        $start = $scroll.Current.HorizontalScrollPercent
        $vertical = $scroll.Current.VerticalScrollPercent
        for ($i = 0; $i -lt 30; $i++) {
            [void][AstraKeyboardTest]::PostMessageW($process.MainWindowHandle, 0x020E, [IntPtr](1 -shl 16), $pos)
        }
        Wait-Until { $scroll.Current.HorizontalScrollPercent -gt $start -and
            $scroll.Current.VerticalScrollPercent -eq $vertical } 'small horizontal wheel deltas without vertical drift'
    }
    Keys '^0'
    Wait-Until { !$scroll.Current.HorizontallyScrollable -and !$scroll.Current.VerticallyScrollable } 'Ctrl+0 fits page'
}
function Check-BackgroundSave([string]$fixture) {
    $workingPdf = Join-Path $testDir 'background-save.pdf'
    $snapshotCopy = Join-Path $testDir 'saved-snapshot.pdf'
    Copy-Item -LiteralPath $fixture -Destination $workingPdf
    Launch $workingPdf
    Page-Count 14
    Focus-On (Element Id 'Scroller')
    Keys 'dd'
    Page-Count 13

    # Windows pauses this private file's atomic replacement until this test closes the oplock.
    # Every operation below must finish while the save is still pending.
    $gate = [AstraSaveGate]::new($workingPdf)
    try {
        Click Id 'SaveButton'
        if (!$gate.WaitForReplace()) { throw 'The first background save did not reach the destination.' }
        if ((Element Id 'SaveAsButton').Current.IsEnabled) { throw 'The document no longer reports an active save.' }
        Wait-Until { (Element Id 'FileLabel').Current.Name.Contains('Saving') } 'saving status while browsing'
        Focus-On (Element Id 'Scroller')
        Keys '4g'
        Page 4
        Keys 'l'
        $scroll = (Element Id 'Scroller').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
        $start = $scroll.Current.VerticalScrollPercent
        Keys 'j'
        Wait-Until { $scroll.Current.VerticalScrollPercent -gt $start } 'continuous scrolling during save'
        Keys 'k'
        Wait-Until { [Math]::Abs($scroll.Current.VerticalScrollPercent - $start) -lt 0.1 } 'scrolling upwards during save'
        (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 12')
        Click Name 'Find'
        Page 11
        Focus-On (Element Id 'Scroller')
        Keys 'hdd'
        Page-Count 12
        if ((Element Id 'SaveAsButton').Current.IsEnabled) { throw 'The save ended before the navigation and edit checks.' }
    }
    finally { $gate.Dispose() }
    if ($gate.ReleasedByTimeout) { throw 'The reader was blocked while the file was being saved.' }
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and (Element Id 'SaveButton').Current.IsEnabled } 'a newer edit remains unsaved'
    Copy-Item -LiteralPath $workingPdf -Destination $snapshotCopy

    # Close during a second save. The window may exit only after the replacement completes.
    $gate = [AstraSaveGate]::new($workingPdf)
    try {
        Click Id 'SaveButton'
        if (!$gate.WaitForReplace()) { throw 'The second background save did not reach the destination.' }
        if (!$process.CloseMainWindow()) { throw 'Could not request close while saving.' }
        if ($process.WaitForExit(300)) { throw 'The window exited before the write completed.' }
    }
    finally { $gate.Dispose() }
    if ($gate.ReleasedByTimeout -or !$process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw 'Close failed to finish the active save.' }
    $process.Dispose()
    $script:process = $null

    # The first snapshot contains original page 12. The second also includes its later deletion.
    Launch $snapshotCopy
    Page-Count 13
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 12')
    Click Name 'Find'
    Page 11
    Close-App
    Launch $workingPdf
    Page-Count 12
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 13')
    Click Name 'Find'
    Page 11
    Close-App
    Write-Output 'Browsed, scrolled both ways, searched and edited during an active save. Confirmed both saved revisions and close during save.'
}
function Check-ModeMenus {
    $top = (Element Id 'Scroller').Current.BoundingRectangle.Top
    foreach ($id in 'ReadMode', 'EditMode', 'ReviewMode') {
        if (!(Element Id $id).Current.HelpText) { throw "Missing hover instructions on $id" }
    }
    if (!(Element Id 'ReadMode').Current.HelpText.Contains('Alt+←')) { throw 'Missing link navigation instructions' }
    Select-Item (Element Id 'ReviewMode')
    Wait-Until { !(Element Id 'NoteTool').Current.IsOffscreen } 'review choices'
    Select-Item (Element Id 'NoteTool')
    Wait-Until { (Element Id 'ReviewMode').Current.HelpText.Contains('便笺') } 'updated review instructions'
    Select-Item (Element Id 'HighlightTool')
    Select-Item (Element Id 'PagesMode')
    Wait-Until { !(Element Id 'SplitCommand').Current.IsOffscreen } 'page options'
    if ((Element Id 'Scroller').Current.BoundingRectangle.Top -ne $top) { throw 'Page options displaced the reader' }
    Focus-On (Element Id 'PagesMode')
    Keys '{ESC}'
    Wait-Until { !(Element Id 'SplitCommand') -or (Element Id 'SplitCommand').Current.IsOffscreen } 'Escape to close options'
    Keys '{DOWN}'
    Wait-Until { (Element Id 'MergeCommand').Current.HasKeyboardFocus } 'keyboard access to page options'
    Keys '{UP}'
    Wait-Until { (Element Id 'DeleteCommand').Current.HasKeyboardFocus } 'keyboard navigation to the last option'
    Keys '{ESC}'
    Wait-Until { (Element Id 'PagesMode').Current.HasKeyboardFocus } 'focus after dismissing the menu'
    Keys 'd3{ENTER}'
    Page-Count 2
    Keys 'u'
    Page-Count 3
    Focus-On (Element Id 'PagesMode')
    Keys '{DOWN}{UP}'
    Wait-Until { (Element Id 'DeleteCommand').Current.HasKeyboardFocus } 'reopening page options'
    Keys '{ENTER}'
    Page-Count 2
    Keys 'u'
    Page-Count 3
    Select-Item (Element Id 'ReadMode')
    Select-Item (Element Id 'ShowBookmarks')
    Expect-Name 'NoBookmarks' '此 PDF 没有内嵌书签'
    Select-Item (Element Id 'ShowThumbs')
}
function Check-ReadingCommands {
    $reader = Element Id 'Scroller'
    $scroll = $reader.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    Wait-Until { (Layout-Selected 'ContinuousButton') -and $scroll.Current.VerticallyScrollable } 'default continuous layout'
    Focus-On $reader
    Keys 'ma'
    Keys '^g'
    Wait-Until { (Element Id 'PageNumber').Current.HasKeyboardFocus } 'Ctrl+G focuses page number'
    (Element Id 'PageNumber').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('10')
    Keys '{ENTER}'
    Page 10
    Keys '%{LEFT}'
    Page 1
    Keys '%{RIGHT}'
    Page 10
    Keys '^g'
    (Element Id 'PageNumber').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('77')
    Keys '{ESC}'
    Page 10
    Keys "'a"
    Page 1
    Keys '^f'
    $search = Element Id 'SearchBox'
    $search.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 11')
    Keys '{ENTER}'
    Page 11
    Keys '%{LEFT}'
    Page 1
    if ((Value 'SearchBox') -ne 'Page 11') { throw 'History cleared the search query' }
    Keys '{ESC}'
    Focus-On $reader
    Keys '10g'
    Page 10
    Select-Item (Element Id 'ShowBookmarks')
    Click Id 'AddMarkButton'
    Wait-Until { Element Name "Mark b · Page 10 ('b)" } 'mouse-created reading mark'
    Click Name "Mark a · Page 1 ('a)"
    Page 1
    Click Name 'Remove mark b'
    Wait-Until { !(Element Name 'Remove mark b') } 'remove a reading mark'
    Select-Item (Element Id 'ShowThumbs')
    $zoom = Element Id 'ZoomLabel'
    Focus-On $zoom
    $zoom.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('125%')
    Keys '{ENTER}'
    Wait-Until { (Value 'ZoomLabel') -eq '125%' -and $reader.Current.HasKeyboardFocus } 'enter a zoom percentage'
    Keys '^1'
    Wait-Until { (Value 'ZoomLabel') -eq '100%' } 'Ctrl+1 actual size'
    Keys '^2'
    Wait-Until { !$scroll.Current.HorizontallyScrollable } 'Ctrl+2 fit width'
    Keys '^0'
    if ((Element Id 'SaveButton').Current.IsEnabled) { throw 'A reading command modified the PDF' }
    Select-Item (Element Id 'SinglePageButton')
    Write-Output 'Verified default continuous scrolling, reading marks, page history and zoom entry.'
}
function Check-Bookmarks([string]$fixture) {
    Launch $fixture
    Page-Count 5
    Expect-Name 'ShowBookmarks' 'Bookmarks'
    Select-Item (Element Id 'ShowBookmarks')
    $tree = Element Id 'BookmarkTree'
    function Bookmark([string]$title) {
        $item = [Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::TreeItem),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $title))
        $tree.FindFirst('Descendants', $item)
    }
    Wait-Until { Bookmark '第二章' } 'Unicode outline'
    Select-Item (Bookmark '第二章')
    Page 2
    Select-Item (Element Id 'TwoPageButton')
    Select-Item (Bookmark 'Details')
    Page 4
    if (!(Layout-Selected 'TwoPageButton')) { throw 'Bookmark changed spread layout' }
    Select-Item (Element Id 'ContinuousButton')
    Select-Item (Bookmark 'Appendix')
    Page 5
    Focus-On (Element Id 'Scroller')
    Keys '%{LEFT}'
    Page 4
    Keys '%{RIGHT}'
    Page 5
    if (!(Layout-Selected 'ContinuousButton')) { throw 'Bookmark changed continuous layout' }
    Select-Item (Bookmark 'Remote')
    Expect-Name 'Status' 'This bookmark has no available page in this document.'
    Page 5
    Focus-On (Element Id 'Scroller')
    Keys 'd1{ENTER}'
    Page-Count 4
    Select-Item (Bookmark 'Details')
    Page 3
    Focus-On (Element Id 'Scroller')
    Keys 'u'
    Page-Count 5
    Focus-On (Bookmark 'Details')
    Keys '{ENTER}'
    Page 4
    Close-App
    Write-Output 'Verified hierarchical, named and unavailable bookmarks, navigation history, page deletion and undo.'
}
function Check-Split([string]$action, [string]$cancel, [string]$folder) {
    Select-Item (Element Id 'PagesMode')
    Click Id 'SplitCommand'
    Expect-Name 'SplitButton' $action
    Expect-Name 'FolderBox' $folder
    Click Name $cancel
    Wait-Until { $window.Current.IsEnabled -and !(Element Id 'CutBox') } 'return from split dialog'
    Select-Item (Element Id 'ReadMode')
}
try {
    Launch
    Wait-Until { $window.Current.Name -eq 'AstraPDF' } 'AstraPDF branding on the welcome window'
    Expect-Name 'Open' 'Open'
    Expect-Name 'UndoButton' 'Undo'
    Language '简体中文'
    Expect-Name 'Open' '打开'
    Close-App

    Launch $copy
    Page-Count 3
    Wait-Until { Layout-Selected 'ContinuousButton' } 'continuous reading on opening a PDF'
    Expect-Name 'Open' '打开'
    Expect-Name 'ReadMode' '阅读'
    Wait-Until { $window.Current.Name.Contains('打开 UI test.pdf') -and $window.Current.Name.Contains('AstraPDF') } 'document title and branding'
    Check-ModeMenus
    Check-Split '拆分' '取消' '输出位置'
    Check-ContinuousReading
    Check-ReaderLayouts
    Focus-On (Element Id 'Scroller')
    Keys 'j'
    Page 2
    Keys 'k'
    Page 1
    Keys '3g'
    Page 3
    Keys '2+g'
    Page 2
    Focus-On (Element Id 'SearchBox')
    Keys 'dd2u3gklh'
    Wait-Until { (Value 'SearchBox') -ceq 'dd2u3gklh' } 'typing navigation keys into search'
    Keys '{HOME}{DELETE}'
    Wait-Until { (Value 'SearchBox') -ceq 'd2u3gklh' } 'editing a search query with Delete'
    Page 2
    Page-Count 3

    Focus-On (Element Id 'Scroller')
    Keys '{DELETE}'
    Page-Count 3
    if ((Element Id 'SaveButton').Current.IsEnabled) { throw 'Delete still changes pages in Read mode' }
    Keys 'dd'
    Page-Count 2
    Keys 'u'
    Page-Count 3
    $thumbList = Element Id 'ThumbList'
    $selection = $thumbList.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
    $items = $thumbList.FindAll('Children', [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem))
    Select-Item $items[0]
    Focus-On $items[0]
    Keys '^a'
    Wait-Until { $selection.Current.GetSelection().Length -eq 3 } 'multiple selected thumbnails'
    Keys 'dd'
    Page-Count 2
    Language 'English'
    Expect-Name 'Open' 'Open'
    Expect-Name 'UndoButton' 'Undo'
    Expect-Name 'SinglePageButton' 'Single page'
    Expect-Name 'TwoPageButton' 'Two pages'
    Expect-Name 'ContinuousButton' 'Continuous'
    Expect-Name 'FullScreenButton' 'Full-screen reading'
    Page-Count 2
    if (!(Element Id 'SaveButton').Current.IsEnabled) { throw 'Language change lost pending edits' }
    Focus-On (Element Id 'Scroller')
    Keys '^z'
    Page-Count 3
    Click Id 'RedoButton'
    Page-Count 2
    Click Id 'SaveButton'
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and !(Element Id 'SaveButton').Current.IsEnabled } 'save'
    Click Id 'UndoButton'
    Page-Count 3
    Click Id 'SaveButton'
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and !(Element Id 'SaveButton').Current.IsEnabled } 'save restored page'
    Check-Split 'Split' 'Cancel' 'Output folder'
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('CHARLIE')
    Click Name 'Find'
    Page 3
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Save')
    Language '简体中文'
    Expect-Name 'ReadMode' '阅读'
    Page 3
    if ((Value 'SearchBox') -cne 'Save') { throw 'Language change modified the search query' }
    Language 'English'
    Expect-Name 'Open' 'Open'
    Close-App

    $fixtureDir = Split-Path -Parent (Resolve-Path -LiteralPath $ThreePageFixture).ProviderPath
    Check-Bookmarks (Join-Path $fixtureDir 'bookmarks.pdf')
    $navigationPdf = Join-Path $fixtureDir 'navigation.pdf'
    if (!(Test-Path -LiteralPath $navigationPdf)) { throw 'Generate navigation.pdf alongside original.pdf using the document tests.' }
    $navigationCopy = Join-Path $testDir 'navigation-test.pdf'
    Copy-Item -LiteralPath $navigationPdf -Destination $navigationCopy
    Launch $navigationCopy
    Expect-Name 'Open' 'Open'
    Page-Count 14
    Check-ReadingCommands
    Focus-On (Element Id 'Scroller')
    Keys '12g'
    Page 12
    Keys '11+g'
    Page 11
    Keys '99g'
    Expect-Name 'Status' 'Enter a page from 1 to 14.'
    Page 11
    Keys '2{ESC}3g'
    Page 3
    Keys 'gg'
    Page 1
    Keys '3j'
    Page 4
    Keys '2k'
    Page 2
    Keys '+g'
    Page 14
    Keys 'd12'
    Page-Count 14
    if ((Element Id 'SaveButton').Current.IsEnabled) { throw 'A numeric command deleted before Enter' }
    Keys '{ENTER}'
    Page-Count 13
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 13')
    Click Name 'Find'
    Page 12
    Focus-On (Element Id 'Scroller')
    Keys 'u'
    Page-Count 14
    foreach ($invalid in 'd0', 'd15', 'd9-3', 'd1-14', 'd3-') {
        Keys ($invalid + '{ENTER}')
        Page-Count 14
        if ((Element Id 'SaveButton').Current.IsEnabled) { throw "Invalid command changed document: $invalid" }
    }
    Keys 'd2-9{ESC}{ENTER}'
    Page-Count 14
    Keys 'd 2 - 10{ENTER}'
    Page-Count 5
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 11')
    Click Name 'Find'
    Page 2
    Focus-On (Element Id 'Scroller')
    Keys '^s'
    Wait-Until { (Element Id 'SaveAsButton').Current.IsEnabled -and !(Element Id 'SaveButton').Current.IsEnabled } 'save inclusive delete range'
    Keys 'u'
    Page-Count 14
    Keys '^y'
    Page-Count 5
    if ((Element Id 'SaveButton').Current.IsEnabled) { throw 'Redo failed to restore saved range deletion' }
    Close-App
    Launch $navigationCopy
    Page-Count 5
    (Element Id 'SearchBox').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Page 14')
    Click Name 'Find'
    Page 5
    Close-App
    Check-SourceChanges $ThreePageFixture
    Check-BackgroundSave $navigationPdf
    Write-Output "AstraPDF bilingual GUI checks passed. Saved PDF: $copy"
}
finally {
    if ($process) {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}
