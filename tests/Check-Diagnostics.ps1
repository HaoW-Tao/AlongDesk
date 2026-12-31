#Requires -RunAsAdministrator
# Simulate actions without calling Windows service or WTS APIs.
$ErrorActionPreference = 'Stop'
$src = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\scripts\AlongDesk-Diagnostics.ps1'))
$tree = [scriptblock]::Create($src).Ast
foreach ($item in $tree.EndBlock.Statements) {
    if ($item -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $item.Name -in 'Get-RepairPlan','Invoke-Change','Get-EventDetail','Get-Assessment','Get-EventAssessment','Repair-HostsText','Confirm-Action') {
        . ([scriptblock]::Create($item.Extent.Text))
    }
}
$components = @("termsrv.dll"); $actions = @{}; $labels = @{}
$state = @{ TermService='Stopped / Disabled / Exit=0'; 'TermService 使用系统 DLL'=$true
            'termsrv.dll'='10.0'; '子会话开关'=$false; '策略 fDenyChildConnections'='未设置' }
function Get-EnvironmentState { $state }
function Write-Record($Text,[switch]$Show) { if ($Text -match '【异常】') { throw $Text } }
function Set-Service($Name,$StartupType) { $state.TermService = "Stopped / $StartupType / Exit=0" }
function Start-Service($Name) { $state.TermService = 'Running / Manual / Exit=0' }
function Get-Service { @{ Status=$state.TermService.Split(' ')[0]; StartType=$state.TermService.Split(' ')[2] } }
function Get-ChildState { $state['子会话开关'] }
function Set-ChildState($Value) { $state['子会话开关']=$Value }
function Test-ChildPresent { $false }
foreach ($step in 'Manual','Start','Enable') {
    if ($step -notin @(Get-RepairPlan $state)) { throw $step }
    Invoke-Change $step
}
if (!(Get-ChildState) -or @(Get-RepairPlan $state).Count) { throw 'healthy' }
Invoke-Change Undo
if (Get-ChildState) { throw 'undo' }
$state['策略 fDenyChildConnections']=1
if (@(Get-RepairPlan $state).Count) { throw 'policy' }
$state['策略 fDenyChildConnections']=0
$state['子会话开关']='Win32=5'
if (@(Get-RepairPlan $state).Count) { throw 'query error' }
$event = @{Id=1026;Level=4;Properties=@($null,@{Value=516})}
if ((Get-EventDetail $event '客户端') -notmatch '0x204') { throw '516' }
$components = @('termsrv.dll')
$state['ActiveX 注册'] = $false
$state.localhost = '非回环（已隐藏）'
$items = @(Get-Assessment $state)
foreach ($check in '【异常】远程桌面控件','【异常】localhost','【读取失败】子会话开关') {
    if (!($items -match $check)) { throw $check }
}
if (Get-EventAssessment @()) { throw 'no events' }
$fail = @{Time=(Get-Date);Text='客户端/1026  信息  A1 Host  断开 reason=516'}
if (!((Get-EventAssessment @($fail)) -match '【异常】.*AlongDesk')) { throw 'failed connection' }
$state['TermService 使用系统 DLL']=$false
$state['mstscax.dll']='10.0'
$state['hosts 错误映射']=$true
$state.SessionEnv='Stopped / Disabled / Exit=0'
if ((@(Get-RepairPlan $state) -join ',') -ne 'ServiceDll,Control,SessionEnv,Hosts') { throw 'action detection' }
$answers = [Collections.Generic.Queue[string]]::new()
foreach ($a in 'N','是','Y','否') { $answers.Enqueue($a) }
function Read-Host($Prompt) { $answers.Dequeue() }
foreach ($expected in $false,$true,$true,$false) {
    if ((Confirm-Action 'test') -ne $expected) { throw 'consent' }
}
$sample = "127.0.0.1 localhost`r`n10.1.1.1 alias LOCALHOST # comment`r`n::1 localhost"
if ((Repair-HostsText $sample) -cne ($sample.Replace('alias LOCALHOST','alias'))) { throw 'hosts aliases' }
if (Repair-HostsText '10.1.1.1 localhost') { throw 'hosts' }
if (Get-EventAssessment @(@{Time=(Get-Date);Text='客户端/1026  信息  A1 Host  断开 reason=3'})) { throw 'logout' }
'PASS'

foreach ($section in 'Plan','Modes','Sharing') { & "$PSScriptRoot/Test-Connection$section.ps1" }

# Capture the generated watchdog in memory. Do not launch it or invoke any policy function.
& {
    foreach ($fn in $tree.EndBlock.Statements) {
        if ($fn -is [Management.Automation.Language.FunctionDefinitionAst] -and
            $fn.Name -in 'Start-DeskWatcher','Read-DeskPolicyValues','Restore-OriginalPolicy',
                'Set-VerifiedValue','Complete-DeskChange','Invoke-DeskLocked') {
            . ([scriptblock]::Create($fn.Extent.Text))
        }
    }
    function Start-Process($FilePath,$WindowStyle,[switch]$PassThru,$ArgumentList) {
        if ($WindowStyle -ne 'Hidden' -or !$PassThru) { throw 'watcher launch contract' }
        $payload = ($ArgumentList -split ' ')[-1]
        $code = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($payload))
        $null = [scriptblock]::Create($code)
        if ($code -notmatch 'Complete-DeskChange' -or $code -notmatch $runId -or $ArgumentList.Length -gt 30000) {
            throw 'watcher payload'
        }
        'captured'
    }
    $runId = [guid]::NewGuid().ToString()
    if ((Start-DeskWatcher) -ne 'captured') { throw 'watcher capture' }
}
$launcher = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/AlongDesk-Diagnostics.cmd'))
if ($launcher.IndexOf('pwsh.exe') -lt 0 -or $launcher.IndexOf('powershell.exe') -lt $launcher.IndexOf('pwsh.exe')) {
    throw 'PowerShell launcher preference'
}
'PASS standalone launcher and generated recovery script (offline only)'
