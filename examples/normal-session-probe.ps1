param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Window', 'Probe')]
    [string] $Mode,
    [Parameter(Mandatory = $true)]
    [string] $RunDirectory,
    [uint32] $HostSession = 1,
    [string] $Phase = 'hidden',
    [int] $DelaySeconds = 0
)

# Ordinary WinForms controls, operated through Win32 messages in the SAME child session.
# This example never sends physical mouse or keyboard input to the main desktop.
# Build AlongDesk.sln in Release before running this source-tree example.
$ErrorActionPreference = 'Stop'
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$RunDirectory = [IO.Path]::GetFullPath($RunDirectory)
$alongdeskCtl = Join-Path $PSScriptRoot '..\src\Cli\bin\Release\net10.0-windows\alongdeskctl.exe'
$currentSession = [Diagnostics.Process]::GetCurrentProcess().SessionId
if ($currentSession -eq $HostSession) { throw 'Run this example in the child session, through process.launch.' }
if (!(Test-Path -LiteralPath $RunDirectory)) { throw 'Create the output directory before starting the example.' }

function Write-Result([string] $Name, $Value) {
    $Value | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $RunDirectory $Name) -Encoding UTF8
}

function Invoke-AlongDesk([string] $Method, [hashtable] $Parameters = @{}) {
    $line = ($Parameters | ConvertTo-Json -Depth 12 -Compress) |
        & $alongdeskCtl --host-session $HostSession $Method --stdin --timeout 5
    $response = ($line -join "`n") | ConvertFrom-Json
    return $response
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if ($Mode -eq 'Window') {
    $form = New-Object Windows.Forms.Form
    $form.Text = '伴随桌面 - 普通控件验证'
    $form.StartPosition = 'Manual'
    $form.Location = New-Object Drawing.Point(50, 50)
    $form.ClientSize = New-Object Drawing.Size(600, 280)
    $form.Font = New-Object Drawing.Font('Segoe UI', 12)
    $text = New-Object Windows.Forms.TextBox
    $text.Name = 'TaskText'
    $text.AccessibleName = 'TaskText'
    $text.Location = New-Object Drawing.Point(24, 30)
    $text.Size = New-Object Drawing.Size(540, 32)
    $check = New-Object Windows.Forms.CheckBox
    $check.Name = 'EnabledOption'
    $check.AccessibleName = 'EnabledOption'
    $check.Text = 'Enable output'
    $check.Location = New-Object Drawing.Point(24, 84)
    $check.AutoSize = $true
    $save = New-Object Windows.Forms.Button
    $save.Name = 'SaveResult'
    $save.AccessibleName = 'SaveResult'
    $save.Text = 'Save result'
    $save.Location = New-Object Drawing.Point(24, 132)
    $save.Size = New-Object Drawing.Size(190, 44)
    $label = New-Object Windows.Forms.Label
    $label.Location = New-Object Drawing.Point(24, 205)
    $label.Size = New-Object Drawing.Size(545, 45)
    $label.Text = 'Waiting for automation'
    $form.Controls.AddRange(@($text, $check, $save, $label))
    $script:ticks = 0
    $timer = New-Object Windows.Forms.Timer
    $timer.Interval = 500
    $timer.Add_Tick({ $script:ticks++; $label.Tag = $script:ticks })
    $save.Add_Click({
        $label.Text = 'Saved: ' + $text.Text
        Write-Result 'control-result.json' @{
            text = $text.Text; enabled = $check.Checked; ticks = $script:ticks
            sessionId = $currentSession; processId = $PID; savedAt = [DateTimeOffset]::Now.ToString('o')
        }
    })
    $form.Add_Shown({
        Write-Result 'window.json' @{
            processId = $PID; sessionId = $currentSession; handle = $form.Handle.ToInt64()
        }
        $timer.Start()
    })
    try { [Windows.Forms.Application]::Run($form) }
    finally { $timer.Dispose(); $form.Dispose() }
    return
}

$report = [ordered]@{ phase = $Phase; sessionId = $currentSession; processId = $PID; startedAt = [DateTimeOffset]::Now.ToString('o') }
if ($DelaySeconds -gt 0) { Start-Sleep -Seconds $DelaySeconds }
try {
    $window = Get-Content -LiteralPath (Join-Path $RunDirectory 'window.json') -Raw | ConvertFrom-Json
    if ($window.sessionId -ne $currentSession) { throw 'Target and probe are in different sessions.' }
    $targetProcess = Get-Process -Id $window.processId
    if ($targetProcess.SessionId -ne $currentSession) { throw 'Target process changed session.' }
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class NormalWindowProbe {
    public delegate bool EnumWindow(IntPtr hwnd, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hwnd, EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wp, string lp, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wp, StringBuilder lp, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp, uint flags, uint timeout, out UIntPtr result);
    public static IntPtr[] Children(IntPtr hwnd) {
        var children = new List<IntPtr>();
        EnumChildWindows(hwnd, (child, _) => { children.Add(child); return true; }, IntPtr.Zero);
        return children.ToArray();
    }
    public static string ClassName(IntPtr hwnd) { var s = new StringBuilder(256); GetClassName(hwnd,s,s.Capacity); return s.ToString(); }
    public static string Text(IntPtr hwnd) { var s = new StringBuilder(1024); GetWindowText(hwnd,s,s.Capacity); return s.ToString(); }
    public static string ReadText(IntPtr hwnd) {
        var s = new StringBuilder(1024); UIntPtr result;
        if (SendMessageTimeout(hwnd, 0x000D, (IntPtr)s.Capacity, s, 2, 2000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("WM_GETTEXT timed out or failed.");
        return s.ToString();
    }
    public static void SetText(IntPtr hwnd, string text) {
        UIntPtr result;
        if (SendMessageTimeout(hwnd, 0x000C, IntPtr.Zero, text, 2, 2000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("WM_SETTEXT timed out or failed.");
    }
    public static ulong Message(IntPtr hwnd, uint message) {
        UIntPtr result;
        if (SendMessageTimeout(hwnd, message, IntPtr.Zero, IntPtr.Zero, 2, 2000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("Control message timed out or failed.");
        return result.ToUInt64();
    }
}
'@
    $handle = [IntPtr][long]$window.handle
    [uint32]$owner = 0
    [void][NormalWindowProbe]::GetWindowThreadProcessId($handle, [ref]$owner)
    if ($owner -ne $window.processId) { throw 'The target handle belongs to a different process.' }
    $controls = @([NormalWindowProbe]::Children($handle))
    $text = @($controls | Where-Object { [NormalWindowProbe]::ClassName($_) -like 'WindowsForms10.EDIT.*' })
    $check = @($controls | Where-Object { [NormalWindowProbe]::Text($_) -eq 'Enable output' })
    $save = @($controls | Where-Object { [NormalWindowProbe]::Text($_) -eq 'Save result' })
    if ($text.Count -ne 1 -or $check.Count -ne 1 -or $save.Count -ne 1) { throw 'Expected one edit, one checkbox and one save button.' }
    # Read application state through its own Save action. Owner-drawn WinForms
    # checkboxes do not necessarily expose their managed state through BM_GETCHECK.
    [void][NormalWindowProbe]::Message($save[0], 0x00F5)
    $before = Get-Content -LiteralPath (Join-Path $RunDirectory 'control-result.json') -Raw | ConvertFrom-Json
    $expected = 'phase=' + $Phase + ' / ' + [char]0x4E2D + [char]0x6587 + ' / automation'
    [NormalWindowProbe]::SetText($text[0], $expected)
    if (!$before.enabled) { [void][NormalWindowProbe]::Message($check[0], 0x00F5) }
    [void][NormalWindowProbe]::Message($save[0], 0x00F5)
    $result = $null
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        Start-Sleep -Milliseconds 100
        try { $result = Get-Content -LiteralPath (Join-Path $RunDirectory 'control-result.json') -Raw | ConvertFrom-Json } catch { continue }
        if ($result.text -eq $expected) { break }
    }
    if (!$result -or $result.text -ne $expected -or !$result.enabled) { throw 'Control output does not match the requested state.' }
    $report.controlResult = $result
    $report.wmSetTextAndGetText = ([NormalWindowProbe]::ReadText($text[0]) -eq $expected)
    if (!$report.wmSetTextAndGetText) { throw 'WM_GETTEXT did not return the requested text.' }
    $report.applicationCheckState = [bool]$result.enabled
    $report.buttonAction = $true
    $rect = New-Object NormalWindowProbe+Rect
    if (![NormalWindowProbe]::GetWindowRect($handle, [ref]$rect)) { throw 'Cannot read the target rectangle.' }
    $bounds = New-Object Drawing.Rectangle($rect.Left, $rect.Top, ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
    $screen = [Windows.Forms.Screen]::FromHandle([IntPtr][long]$window.handle).Bounds
    $report.screen = @{ width = $screen.Width; height = $screen.Height }
    $report.window = @{ x = $bounds.X; y = $bounds.Y; width = $bounds.Width; height = $bounds.Height; targetProcessId = $window.processId }
    try {
        $bitmap = New-Object Drawing.Bitmap([int]$bounds.Width, [int]$bounds.Height)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen([int]$bounds.X, [int]$bounds.Y, 0, 0, $bitmap.Size)
            $bitmap.Save((Join-Path $RunDirectory ($Phase + '.png')), [Drawing.Imaging.ImageFormat]::Png)
            $report.capture = 'saved'
        }
        finally { $graphics.Dispose(); $bitmap.Dispose() }
    }
    catch { $report.capture = $_.Exception.Message }

    try {
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $root = [Windows.Automation.AutomationElement]::FromHandle($handle)
        $allControls = $root.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
        $report.uiAutomationControls = @(foreach ($item in $allControls) {
            @{ name = $item.Current.Name; className = $item.Current.ClassName;
                patterns = @($item.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName }) }
        })
    }
    catch { $report.uiAutomationError = $_.Exception.Message }

    $status = Invoke-AlongDesk 'session.status'
    $report.status = $status
    $report.forbiddenControl = Invoke-AlongDesk 'session.logoff' @{ sessionId = $currentSession }
    $report.completedAt = [DateTimeOffset]::Now.ToString('o')
    $report.ok = $true
}
catch { $report.ok = $false; $report.error = $_.Exception.ToString() }
Write-Result ($Phase + '.json') $report
try {
    $reply = Invoke-AlongDesk 'message.send' @{
        to = 'main'; channel = 'normal-session-probe'
        payload = @{ phase = $Phase; ok = $report.ok; resultPath = (Join-Path $RunDirectory ($Phase + '.json')); sessionId = $currentSession }
    }
    Write-Result ($Phase + '-reply.json') $reply
}
catch { Write-Result ($Phase + '-reply.json') @{ error = $_.Exception.ToString() } }
