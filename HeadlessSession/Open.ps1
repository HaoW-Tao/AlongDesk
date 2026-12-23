#Requires -Version 5.1
param(
    [ValidateSet('Auto','DXGI','DXGISync','WGC')][string]$Capture,
    [ValidateSet(60,120,144,240,333)][int]$Hz,
    [switch]$ViewOnly, [switch]$AutoConnect, [switch]$TestMode,
    [switch]$SkipAudioCheck, [switch]$KeepFullAudio, [switch]$NativeMainAudio, [switch]$Elevated
)
$ErrorActionPreference='Stop'
$exe = Join-Path $PSScriptRoot '..\AlongDesk.exe'
if (!(Test-Path -LiteralPath $exe)) { $exe = Join-Path $PSScriptRoot '..\src\Host\bin\Release\net10.0-windows\AlongDesk.exe' }
$options = @('--route','full')
if ($Capture) {
    $mode = if ($Capture -eq 'DXGISync') { 'dxgiSync' } else { $Capture.ToLowerInvariant() }
    $options += @('--full-capture',$mode)
}
if ($Hz) { $options += @('--full-hz',$Hz) }
if ($ViewOnly -or $TestMode) { $options += '--view-only' }
if ($TestMode) { $options += '--suppress-startup' }
if ($AutoConnect) { $options += '--connect' }
if ($SkipAudioCheck) { $options += '--skip-audio-check' }
if ($KeepFullAudio) { $options += '--keep-full-audio' }
if ($NativeMainAudio) { $options += '--native-main-audio' }
Start-Process -FilePath $exe -Verb RunAs -ArgumentList $options
