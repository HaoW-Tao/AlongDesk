param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\dist'), [switch]$CmdOnly)
# Bundle the same readable PowerShell source into a standalone UTF-8 CMD (no BOM).
$ErrorActionPreference = 'Stop'
$out = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($out)
$cmd = Join-Path $out 'AlongDesk-环境诊断与修复.cmd'
$launcher = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AlongDesk-Diagnostics.cmd'))
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AlongDesk-Diagnostics.ps1'))
$joined = $launcher.TrimEnd() + [Environment]::NewLine + '#BeginDiagnosticPowerShell' + [Environment]::NewLine + $source
[IO.File]::WriteAllText($cmd, ($joined -replace '\r?\n',[Environment]::NewLine), [Text.UTF8Encoding]::new($false))
if ($CmdOnly) { return }
Compress-Archive -LiteralPath $cmd -DestinationPath (Join-Path $out 'AlongDesk-环境诊断与修复.zip') -Force
