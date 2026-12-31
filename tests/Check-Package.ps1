#Requires -RunAsAdministrator
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path -LiteralPath $Package).Path
$full = Join-Path $root 'HeadlessSession'
$cmd = [IO.File]::ReadAllText((Join-Path $root 'AlongDesk-环境诊断与修复.cmd'))
$parts = $cmd -split '#BeginDiagnosticPowerShell', 2
if ($parts.Count -ne 2 -or !$parts[0].Contains('pwsh.exe') -or !$parts[0].Contains('powershell.exe')) {
    throw 'Incomplete diagnostics launcher.'
}
$body = [scriptblock]::Create($parts[1])
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/AlongDesk-Diagnostics.ps1'))
if (($parts[1].Trim() -replace '\r','') -cne ($source.Trim() -replace '\r','') -or
    'Restore' -notin $body.Ast.ParamBlock.Parameters.Name.VariablePath.UserPath) { throw 'Embedded diagnostics mismatch.' }
foreach ($name in @('AlongDesk.exe','alongdeskctl.exe','alongdesk-worker.exe','alongdesk-mcp.exe',
    'AlongDesk.Preview.dll','sdk/AlongDesk.Client.dll','runtime/host/fxr','HeadlessSession/Open.ps1',
    'HeadlessSession/Open Desktop.cmd','HeadlessSession/Connect Directly.cmd','HeadlessSession/View Only Test.cmd',
    'HeadlessSession/Play Audio.cmd','HeadlessSession/Audio/Play.ps1',
    'HeadlessSession/Audio/InstallDesktopAudio.ps1','HeadlessSession/licenses/WinPcmFork-MIT.txt',
    'docs/session-routes.md','docs/session-routes.zh-CN.md','HeadlessSession/README.zh-CN.md')) {
    if (!(Test-Path -LiteralPath (Join-Path $root $name))) { throw "Missing $name" }
}
# Elevated test runs alone cannot detect clients that fail to start from a normal IDE.
foreach ($name in 'alongdeskctl.exe','alongdesk-mcp.exe','AlongDesk.exe','alongdesk-worker.exe') {
    $expected = if ($name -in 'alongdeskctl.exe','alongdesk-mcp.exe') { 'asInvoker' } else { 'requireAdministrator' }
    $image = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $root $name)))
    if ($image -notmatch '<requestedExecutionLevel\s+level="([^"]+)"' -or $Matches[1] -ne $expected) {
        throw "$name must request $expected."
    }
}
# Check the actual shared native ABI, without starting a capture or opening an adapter.
$preview = [Runtime.InteropServices.NativeLibrary]::Load((Join-Path $root 'AlongDesk.Preview.dll'))
try {
    foreach ($export in 'ProbePreview','OpenViewerOnAdapter','PresentNext','CloseViewer','CaptureDesktop','CaptureDxgi','DrawBenchmark','ReadBenchmark','SyncViewer',
        'OpenRecording','StartRecording','ReadRecording','CloseRecording','StartStandardApplication') {
        [void][Runtime.InteropServices.NativeLibrary]::GetExport($preview, $export)
    }
} finally {
    [Runtime.InteropServices.NativeLibrary]::Free($preview)
}
if (Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object Name -Match '^(Desk2K|DeskView)\.') {
    throw 'Retired viewer in package.'
}
foreach ($name in 'Private','Runs','App','native','tests') {
    if (Test-Path -LiteralPath (Join-Path $full $name)) { throw "Unexpected Full folder: $name" }
}
$files = @('FullBroker.exe','FullHost.dll')
$diff = Compare-Object ($files + 'Audio') @(Get-ChildItem -LiteralPath "$full/out" -Name)
if ($diff) { throw "Unexpected Full payload: $($diff.InputObject)" }
$diff = Compare-Object @('AudioRelay.exe','AlongDeskTap.dll','WinPcmFork.dll','WinPcmForkSetup.exe','WinPcmForkEffect.dll') @(Get-ChildItem -LiteralPath "$full/out/Audio" -Name)
if ($diff) { throw "Unexpected audio payload: $($diff.InputObject)" }
$license = Get-FileHash -LiteralPath "$full/licenses/WinPcmFork-MIT.txt"
if ($license.Hash -ne (Get-FileHash -LiteralPath "$PSScriptRoot/../third_party/WinPcmFork/LICENSE").Hash) {
    throw 'WinPcmFork notice mismatch.'
}
$router = [Runtime.InteropServices.NativeLibrary]::Load("$full/out/Audio/WinPcmFork.dll")
try {
    foreach ($export in 'WPF_StartRouter','WPF_StopRouter','WPF_Attach','WPF_Detach','WPF_SetVolume','WPF_GetStatus',
        'WPF_StartMixer','WPF_ReadMixer','WPF_StopMixer','WPF_StartReceiver','WPF_StopReceiver') {
        [void][Runtime.InteropServices.NativeLibrary]::GetExport($router, $export)
    }
} finally {
    [Runtime.InteropServices.NativeLibrary]::Free($router)
}
$audio = & "$root/alongdeskctl.exe" audioPlugin.status | ConvertFrom-Json
if ($LASTEXITCODE -or !$audio.ok -or $audio.result.legacyInstalled -isnot [bool] -or
    $audio.result.legacy -ne $audio.result.legacyInstalled -or ($audio.result.legacyInstalled -and $audio.result.ready)) {
    throw 'Read-only audio plugin status failed.'
}
$description = & "$root/alongdeskctl.exe" computer.describe | ConvertFrom-Json
if ($LASTEXITCODE -or !$description.ok -or $description.result.protocolVersion -cne '0.9' -or $description.result.computerProtocol -ne 1) { throw 'CLI probe failed' }

$list = '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}'
foreach ($mode in 'agent','all') {
    $expected = if ($mode -eq 'agent') { 10 } else { 31 }
    $reply = $list | & "$root/alongdesk-mcp.exe" --toolset $mode | ConvertFrom-Json
    if ($LASTEXITCODE -or $reply.result.tools.Count -ne $expected) { throw "Unexpected MCP $mode toolset." }
    Write-Output "MCP $mode tools: $expected"
}

# Probe only exports and console eligibility from the administrator test runner. No login.
$p = Start-Process -FilePath "$root/alongdesk-worker.exe" -ArgumentList '--check-full-support' -WorkingDirectory $root -WindowStyle Hidden -PassThru -Wait
if ($p.ExitCode -notin 0,30,31,60) { throw "Full runtime probe failed: $($p.ExitCode)" }
Write-Output "Packaged CLI and Full Worker loaded. Full export probe: $($p.ExitCode). No session created."
