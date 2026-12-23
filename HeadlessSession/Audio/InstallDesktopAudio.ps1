#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [string]$BuildDirectory = "$PSScriptRoot\..\out\Audio",
    [switch]$StageDevice,
    [ValidateRange(1,2147483647)][int]$Capacity = 1024
)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Run in 64-bit PowerShell.' }
$root = [IO.Path]::GetFullPath("$PSScriptRoot\..\..")
$ctl = @("$root\alongdeskctl.exe", "$root\src\Cli\bin\Release\net10.0-windows\alongdeskctl.exe",
    "$root\src\Cli\bin\Debug\net10.0-windows\alongdeskctl.exe") | Where-Object { [IO.File]::Exists($_) } | Select-Object -First 1
if (!$ctl) { throw 'Build AlongDesk.sln or use the complete release package.' }
$method = if ($Uninstall) { 'audioPlugin.uninstall' } else { 'audioPlugin.reset' }
$body = @{confirm=$true; ifNeeded=$true; capacity=$Capacity; buildDirectory=[IO.Path]::GetFullPath($BuildDirectory)}
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$response = $body | ConvertTo-Json -Compress | & $ctl $method --stdin | ConvertFrom-Json
if ($LASTEXITCODE -or !$response.ok) { throw "Audio installation failed ($($response.error.code))." }
if ($StageDevice -and !$Uninstall) {
    $endpoint = & "$BuildDirectory\WinPcmForkSetup.exe" status --json | ConvertFrom-Json
    if ($LASTEXITCODE -or !$endpoint.ready -or !$endpoint.device) { throw 'Default output unavailable.' }
    [IO.File]::WriteAllText("$PSScriptRoot\desktop-audio",$endpoint.device)
}
