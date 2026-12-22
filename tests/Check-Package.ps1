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
    'HeadlessSession/Audio/InstallDesktopAudio.ps1',
    'docs/session-routes.md','docs/session-routes.zh-CN.md','HeadlessSession/README.zh-CN.md')) {
    if (!(Test-Path -LiteralPath (Join-Path $root $name))) { throw "Missing $name" }
}
foreach ($name in 'Private','Runs','App','native','tests') {
    if (Test-Path -LiteralPath (Join-Path $full $name)) { throw "Unexpected Full folder: $name" }
}
$files = @('HeadlessSession.exe','HeadlessSession.dll','HeadlessSession.deps.json',
    'HeadlessSession.runtimeconfig.json','FullBroker.exe','FullHost.dll','Desk2K.dll','ConsoleAudio.exe')
$diff = Compare-Object ($files + 'Audio') @(Get-ChildItem -LiteralPath "$full/out" -Name)
if ($diff) { throw "Unexpected Full payload: $($diff.InputObject)" }
$diff = Compare-Object @('AudioRelay.exe','AlongDeskTap.dll','SessionAudio.dll','SessionSetup.exe','SessionEffect.dll') @(Get-ChildItem -LiteralPath "$full/out/Audio" -Name)
if ($diff) { throw "Unexpected audio payload: $($diff.InputObject)" }
$description = & "$root/alongdeskctl.exe" computer.describe | ConvertFrom-Json
if ($LASTEXITCODE -or !$description.ok -or $description.result.computerProtocol -ne 1) { throw 'CLI probe failed' }

# Test the exact run depth without elevation, saved credentials, UI or a login.
$probe = Join-Path $root ('probe-' + [guid]::NewGuid().ToString('N'))
$work = Join-Path $probe ('Runs/Full-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
try {
    foreach ($name in $files) { Copy-Item -LiteralPath "$full/out/$name" -Destination $work }
    Copy-Item -LiteralPath "$full/out/Audio/SessionAudio.dll" -Destination $work
    $p = Start-Process -FilePath "$work/HeadlessSession.exe" -ArgumentList '--check-support' -WorkingDirectory $work -WindowStyle Hidden -PassThru -Wait
    # CI may be outside the active console (60) or have no experimental WTS exports (30/31).
    if ($p.ExitCode -notin 0,30,31,60) { throw "Full runtime probe failed: $($p.ExitCode)" }
    Write-Output "Packaged CLI and Full runtime loaded. Full export probe: $($p.ExitCode). No session created."
} finally {
    $resolved = (Resolve-Path -LiteralPath $probe).Path
    if ((Split-Path $resolved -Parent) -eq $root -and (Split-Path $resolved -Leaf) -match '^probe-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
