#requires -Version 5.1
<#
.SYNOPSIS
    AlongDesk 子会话诊断、修复和复测。默认只采集，-Repair 开启交互式修复。
.DESCRIPTION
    在主桌面复现一次，保留 AlongDesk 窗口，再运行本脚本。
    使用 -Repair -WhatIf 可预览，不会写入系统设置。每一步先落盘，再操作。
    -Restore 显示经典身份验证策略的备份，确认后还原。
    -RestoreChildDisabled 仅用于撤销本工具曾经执行的子会话启用操作。
#>
[CmdletBinding(SupportsShouldProcess,DefaultParameterSetName='Repair')]
param(
    [Parameter(ParameterSetName='Repair')][switch]$Repair,
    [Parameter(ParameterSetName='Restore')][switch]$Restore,
    [Parameter(ParameterSetName='Undo')][switch]$RestoreChildDisabled,
    [ValidateRange(1,240)][int]$Minutes = 30,
    [string]$OutputDirectory = $PSScriptRoot
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) {
    throw '请从 Windows 主桌面使用 64 位 PowerShell 运行。'
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
$system = [Environment]::SystemDirectory
$hostsPath = "$system\drivers\etc\hosts"
$latin = [Text.Encoding]::GetEncoding(28591)
$terminal = 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server'
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services'
$rdp = "$terminal\WinStations\RDP-Tcp"
$components = 'termsrv.dll','mstscax.dll','rdpcorets.dll','wtsapi32.dll'
$started = Get-Date
$encoding = [Text.UTF8Encoding]::new($true)
$report = $null
$name = 'AlongDesk-环境诊断报告-' + $started.ToString('yyyyMMdd-HHmmss-fff') + '.txt'
foreach ($dir in $OutputDirectory,[Environment]::GetFolderPath('DesktopDirectory'),$env:TEMP) {
    if (!$dir) { continue }
    try {
        $candidate = Join-Path $dir $name
        $stream = [IO.File]::Open($candidate,'CreateNew','Write')
        $stream.Dispose()
        $report = $candidate
        break
    } catch { continue }
}
if (!$report) { throw '无法保存报告，已取消操作。' }

function Write-Record([string]$Text, [switch]$Show) {
    [IO.File]::AppendAllText($report, $Text + [Environment]::NewLine, $encoding)
    if ($Show) {
        $color = switch -Wildcard ($Text) {
            '【异常】*' { 'Red' }
            '【正常】*' { 'Green' }
            '【注意】*' { 'Yellow' }
            '【已修复】*' { 'Green' }
            '【待*' { 'Yellow' }
            '【读取失败】*' { 'Yellow' }
        }
        if ($color) { Write-Host $Text -ForegroundColor $color } else { Write-Host $Text }
    }
}
function Write-Section($Title) {
    Write-Record ([Environment]::NewLine + '━━ ' + $Title + ' ━━') -Show
}
function Get-Failure($Record) {
    $e = $Record.Exception.GetBaseException()
    if ($e -is [ComponentModel.Win32Exception]) { return "Win32=$($e.NativeErrorCode)" }
    return ('{0} 0x{1:X8}' -f $e.GetType().Name,$e.HResult)
}
function Get-Setting($Path,$Key) {
    if (!(Test-Path -LiteralPath $Path)) { return $null }
    (Get-ItemProperty -LiteralPath $Path).$Key
}
function Get-NumberSetting($Path,$Key) {
    try {
        $v = Get-Setting $Path $Key
        if ($null -eq $v) { return '未设置' }
        if ($v -is [int]) { return $v }
        '类型异常'
    } catch { '读取失败' }
}

# 与 Host 的 ChildSessionNative 使用同一组 Windows 接口，查询失败不能视作关闭。
function Initialize-Wts {
    if ('AlongDeskDiagnostics.Wts' -as [type]) { return }
    Add-Type -Namespace AlongDeskDiagnostics -Name Wts -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("wtsapi32.dll", SetLastError=true)]
public static extern bool WTSIsChildSessionsEnabled(out bool enabled);
[System.Runtime.InteropServices.DllImport("wtsapi32.dll", SetLastError=true)]
public static extern bool WTSEnableChildSessions(bool enable);
[System.Runtime.InteropServices.DllImport("wtsapi32.dll", SetLastError=true)]
public static extern bool WTSGetChildSessionId(out uint id);
"@
}
function Get-ChildState {
    Initialize-Wts
    $on = $false
    if (![AlongDeskDiagnostics.Wts]::WTSIsChildSessionsEnabled([ref]$on)) {
        throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    return $on
}
function Test-ChildPresent {
    Initialize-Wts
    [uint32]$id = 0
    if (![AlongDeskDiagnostics.Wts]::WTSGetChildSessionId([ref]$id)) {
        $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
        if ($code -eq 1168) { return $false }
        throw [ComponentModel.Win32Exception]::new($code)
    }
    return $id -ne [uint32]::MaxValue
}
function Set-ChildState([bool]$Enabled) {
    Initialize-Wts
    if (![AlongDeskDiagnostics.Wts]::WTSEnableChildSessions($Enabled)) {
        throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
}

function Get-EnvironmentState {
    $state = [ordered]@{}
    try {
        $os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        $state['Windows'] = "$($os.EditionID) $($os.DisplayVersion) Build $($os.CurrentBuild).$($os.UBR) $env:PROCESSOR_ARCHITECTURE"
    } catch { $state['Windows'] = Get-Failure $_ }
    $hosts = @(Get-Process -Name AlongDesk -ErrorAction SilentlyContinue)
    $state['AlongDesk'] = '未检测到正在运行的 Host'
    if ($hosts.Count) {
        try {
            $ver = $hosts[0].MainModule.FileVersionInfo.FileVersionRaw
            if (!$ver) { throw 'no version' }
            $state['AlongDesk'] = "运行中 $ver"
        } catch { $state['AlongDesk'] = '运行中，版本不可读（进程权限或已退出）' }
    }
    try { $state['子会话开关'] = Get-ChildState } catch { $state['子会话开关'] = Get-Failure $_ }
    try { $state['已有子会话'] = Test-ChildPresent } catch { $state['已有子会话'] = Get-Failure $_ }
    $state['fDenyChildConnections'] = Get-NumberSetting $terminal fDenyChildConnections
    $state['策略 fDenyChildConnections'] = Get-NumberSetting $policy fDenyChildConnections
    try {
        $clsid = 'Registry::HKEY_CLASSES_ROOT\CLSID\{A0C63C30-F08D-4AB4-907C-34905D770C7D}\InprocServer32'
        $state['ActiveX 注册'] = (Test-Path -LiteralPath $clsid) -and
            ((Get-Item -LiteralPath $clsid).GetValue('') -eq "$system\mstscax.dll")
    } catch { $state['ActiveX 注册'] = Get-Failure $_ }
    foreach ($svc in 'TermService','UmRdpService','SessionEnv') {
        try {
            $s = Get-CimInstance Win32_Service -Filter "Name='$svc'" -OperationTimeoutSec 6
            if (!$s) { $state[$svc] = '未找到'; continue }
            $state[$svc] = "$($s.State) / $($s.StartMode) / Exit=$($s.ExitCode)"
        } catch { $state[$svc] = Get-Failure $_ }
    }
    try {
        $dll = Get-Setting 'HKLM:\SYSTEM\CurrentControlSet\Services\TermService\Parameters' ServiceDll
        $state['TermService 使用系统 DLL'] = $dll -eq "$system\termsrv.dll"
    } catch { $state['TermService 使用系统 DLL'] = Get-Failure $_ }
    foreach ($file in $components) {
        try {
            $path = Join-Path $system $file
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { $state[$file]='缺失'; continue }
            $state[$file] = (Get-Item -LiteralPath $path).VersionInfo.FileVersionRaw.ToString()
        } catch { $state[$file] = Get-Failure $_ }
    }
    $state['普通 RDP fDenyTSConnections'] = Get-NumberSetting $terminal fDenyTSConnections
    $state['策略 fDenyTSConnections'] = Get-NumberSetting $policy fDenyTSConnections
    foreach ($key in 'PortNumber','fEnableWinStation','UserAuthentication','SecurityLayer') {
        $state[$key] = Get-NumberSetting $rdp $key
    }
    try {
        $state['localhost'] = $(foreach ($ip in [Net.Dns]::GetHostAddresses('localhost')) {
            if ([Net.IPAddress]::IsLoopback($ip)) { $ip.ToString() } else { '非回环（已隐藏）' }
        }) -join ', '
    } catch { $state['localhost'] = Get-Failure $_ }
    try {
        $state['hosts 错误映射'] = (Test-Path -LiteralPath $hostsPath) -and
            ((Get-HostsText) -cne $latin.GetString([IO.File]::ReadAllBytes($hostsPath)))
    } catch { $state['hosts 错误映射'] = '读取失败' }
    $port = $state.PortNumber
    if ($port -is [int] -and $port -gt 0 -and $port -le 65535) {
        try {
            $listeners = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
            $state['普通 RDP 端口有监听'] = @($listeners | Where-Object Port -eq $port).Count -gt 0
        } catch { $state['普通 RDP 端口有监听'] = Get-Failure $_ }
    }
    return $state
}
function Write-ComponentFingerprints {
    Write-Record '  系统文件 SHA256（仅用于比对同版本文件，差异不直接判为损坏）'
    foreach ($file in $components) {
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                $digest = $sha.ComputeHash([IO.File]::ReadAllBytes((Join-Path $system $file)))
                $hash = [BitConverter]::ToString($digest).Replace('-','')
            } finally { $sha.Dispose() }
            Write-Record "    $file  $hash"
        } catch { Write-Record "    $file  $(Get-Failure $_)" }
    }
}

function Get-RepairPlan($State) {
    if (@('TermService','UmRdpService','SessionEnv' | Where-Object { $State[$_] -eq '未找到' }).Count) { 'SystemFiles' }
    elseif (@($components | Where-Object { $State[$_] -eq '缺失' }).Count) { 'Files' }
    if ($State['TermService 使用系统 DLL'] -is [bool] -and !$State['TermService 使用系统 DLL'] -and
        $State['termsrv.dll'] -match '^\d+\.') { 'ServiceDll' }
    if ($State['ActiveX 注册'] -is [bool] -and !$State['ActiveX 注册'] -and
        $State['mstscax.dll'] -match '^\d+\.') { 'Control' }
    if ($State['TermService 使用系统 DLL'] -is [bool] -and $State['TermService 使用系统 DLL'] -and
        $State['termsrv.dll'] -match '^\d+\.') {
        if ($State.TermService -like '* / Disabled /*') { 'Manual' }
        if ($State.TermService -match '^Stopped / (Manual|Auto) /') { 'Start' }
    }
    foreach ($svc in 'UmRdpService','SessionEnv') {
        if ($State[$svc] -like '* / Disabled /*') { $svc }
    }
    if ($State.TermService -like 'Running / *' -and $State['子会话开关'] -is [bool] -and !$State['子会话开关'] -and
        $State['策略 fDenyChildConnections'] -in @('未设置',0)) { 'Enable' }
    if ($State['hosts 错误映射'] -eq $true) { 'Hosts' }
}

function Get-Assessment($State) {
    foreach ($svc in 'TermService','UmRdpService','SessionEnv') {
        $title = @{TermService='远程桌面'; UmRdpService='设备重定向'; SessionEnv='会话配置'}[$svc]
        $title += "服务（$svc）"
        switch -Wildcard ($State[$svc]) {
            '* / Disabled /*' { "【异常】$title 已禁用" }
            'Running / *' { "【正常】$title 正在运行" }
            'Stopped / *' {
                if ($svc -eq 'TermService') { "【待启动】$title 已停止" }
                else { "【正常】$title 按需启动，当前已停止" }
            }
            '未找到' { "【异常】系统缺少 $title，需修复 Windows 组件" }
            default { "【读取失败】$title  $($State[$svc])" }
        }
    }
    foreach ($key in '子会话开关','ActiveX 注册','TermService 使用系统 DLL') {
        if ($State[$key] -isnot [bool]) { "【读取失败】$key  $($State[$key])"; continue }
        switch ($key) {
            '子会话开关' {
                if ($State[$key]) { '【正常】子会话已启用' }
                else { '【待启用】子会话已关闭' }
            }
            'ActiveX 注册' {
                if ($State[$key]) { '【正常】远程桌面控件已注册到系统 mstscax.dll' }
                else { '【异常】远程桌面控件注册缺失或路径错误' }
            }
            'TermService 使用系统 DLL' {
                if ($State[$key]) { '【正常】远程桌面服务指向系统 termsrv.dll' }
                else { '【异常】远程桌面服务组件路径缺失或已被替换' }
            }
        }
    }
    if ($State['策略 fDenyChildConnections'] -notin @('未设置',0)) {
        '【需核实】请管理员核对子会话策略 fDenyChildConnections'
    }
    $valid = 0
    foreach ($file in $components) {
        if ($State[$file] -eq '缺失') { "【异常】系统文件 $file 缺失" }
        elseif ($State[$file] -match '^\d+\.') { $valid++ }
        else { "【读取失败】$file 版本信息" }
    }
    if ($valid -eq $components.Count) { "【正常】$valid 个远程桌面系统文件均存在，版本可读" }
    if ($State['hosts 错误映射'] -eq $true) { '【异常】hosts 将 localhost 指向非回环地址' }
    elseif ($State.localhost -match '非回环') { '【异常】localhost 解析到非回环地址，请检查 DNS 或代理设置' }
    elseif ($State.localhost -match '^(::1|127\.)') { "【正常】localhost 指向本机（$($State.localhost)）" }
    else { '【读取失败】localhost 名称解析' }
}
function Write-Assessment($State) {
    $items = @(Get-Assessment $State)
    $issues = @($items | Where-Object { !$_.StartsWith('【正常】') })
    foreach ($line in $issues) { Write-Record $line -Show }
    foreach ($line in $items) { if ($line.StartsWith('【正常】')) { Write-Record $line -Show } }
    if (!$issues.Count) { Write-Record '环境检查全部通过。' -Show }
}
function Write-Snapshot($State) {
    Write-Record '---- 配置明细 ----'
    foreach ($item in $State.GetEnumerator()) { Write-Record ('  {0} = {1}' -f $item.Key,$item.Value) }
}

function Get-EventAssessment($Events) {
    $hostEvents = @($Events | Where-Object { $_.Text -match '^客户端/1026 .* Host |^AlongDesk  (host.error|session.wait_timeout|transport.connected)$' } | Sort-Object Time)
    if (!$hostEvents.Count) { return }
    $last = $hostEvents[-1]
    $time = $last.Time.ToString('HH:mm:ss')
    switch -Regex ($last.Text) {
        'reason=(516|264)\b' { "【异常】$time AlongDesk 连接失败，$($last.Text.Split('=')[-1])" }
        'host\.error' { "【异常】$time AlongDesk 主程序报错" }
        'session\.wait_timeout' { "【异常】$time AlongDesk 等待桌面超时" }
        'transport\.connected' { "【记录】$time AlongDesk 已建立连接" }
    }
}

# 只取明确允许的数字和事件名，不复制消息、地址、会话号、账号或完整日志。
$channels = [ordered]@{
    'TerminalServices-RDPClient' = '客户端'
    'TerminalServices-RemoteConnectionManager' = '连接管理'
    'TerminalServices-LocalSessionManager' = '会话管理'
    'RemoteDesktopServices-RdpCoreTS' = 'RDP核心'
}
$labels = @{
    '客户端/1024'='开始连接'; '客户端/1026'='断开'; '客户端/226'='状态转换异常'
    '连接管理/1149'='身份验证成功'; '会话管理/21'='登录成功'
    '会话管理/22'='收到 Shell 启动通知'; '会话管理/23'='注销成功'
    '会话管理/24'='会话断开'; '会话管理/25'='重新连接成功'
}
function Get-EventDetail($Event,$Source) {
    $key = "$Source/$($Event.Id)"
    $detail = $labels[$key]
    if ($key -eq '客户端/1026') {
        $reason = [string]$Event.Properties[1].Value
        if ($reason -match '^\d{1,10}$') {
            $detail += " reason=$reason"
            switch ($reason) {
                '516' { $detail += ' (0x204) Socket 连接失败' }
                '3'   { $detail += ' 服务端断开' }
                '1'   { $detail += ' 客户端主动断开' }
                '264' { $detail += ' 连接超时' }
            }
        }
    }
    if ($Event.Level -in 1,2,3) {
        $xml = [xml]$Event.ToXml()
        foreach ($node in $xml.Event.EventData.Data) {
            if ($node.Name -notin 'Error Code','ErrorCode','HResult','StatusCode') { continue }
            $value = $node.InnerText
            if ($value -match '^-?\d{1,10}$') { $detail += (' code=0x{0:X8}' -f ([long]$value -band 4294967295L)) }
            elseif ($value -match '^0x[0-9a-f]{1,8}$') { $detail += " code=$value" }
        }
    }
    return $detail
}
function Write-Timeline([datetime]$From,[datetime]$Until) {
    Write-Record ("连接事件  {0:MM-dd HH:mm:ss} 至 {1:MM-dd HH:mm:ss}" -f $From,$Until)
    $events = [Collections.Generic.List[object]]::new()
    $groups = @{}
    $processes = @(Get-Process AlongDesk -ErrorAction SilentlyContinue)
    foreach ($channel in $channels.Keys) {
        $source = $channels[$channel]
        $filter = @{ LogName="Microsoft-Windows-$channel/Operational"; StartTime=$From; EndTime=$Until }
        if ($source -eq 'RDP核心') { $filter.Level = 1,2,3 }
        try {
            $batch = @(Get-WinEvent -FilterHashtable $filter -MaxEvents 120)
        } catch {
            if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { Write-Record "  $source  无匹配事件" }
            else { Write-Record "$source 日志读取失败 $(Get-Failure $_)" }
            continue
        }
        if ($batch.Count -eq 120) { Write-Record "  $source  已达 120 条上限，较早事件可能被截断。" }
        foreach ($event in $batch) {
            $key = "$source/$($event.Id)"
            if (!$labels.ContainsKey($key) -and $event.Level -notin 1,2,3) { continue }
            $link = ''
            if ($event.ActivityId -and $event.ActivityId -ne [guid]::Empty) {
                $id = $event.ActivityId.ToString()
                if (!$groups.ContainsKey($id)) { $groups[$id] = 'A' + ($groups.Count+1) }
                $link = $groups[$id]
            }
            if ($source -eq '客户端') {
                foreach ($proc in $processes) {
                    try {
                        if ($event.ProcessId -eq $proc.Id -and $proc.StartTime -le $event.TimeCreated) { $link += ' Host' }
                    } catch { continue }
                }
            }
            try { $detail = Get-EventDetail $event $source } catch { $detail = '附加字段无法读取' }
            $level = switch ($event.Level) { 1 {'严重'} 2 {'错误'} 3 {'警告'} default {'信息'} }
            $events.Add([pscustomobject]@{ Time=$event.TimeCreated; Text="$key  $level  $link  $detail" })
        }
    }
    $log = Join-Path $env:LOCALAPPDATA 'AlongDesk\logs\host.jsonl'
    $allowed = 'host.started','host.error','transport.connected','transport.retry','transport.disconnected','transport.logon_notice',
               'session.wait_timeout','session.changed','startup.restore_failed'
    $count = 0
    try {
        if (Test-Path -LiteralPath $log) {
            foreach ($line in (Get-Content -LiteralPath $log -Encoding UTF8 -Tail 6000)) {
                if ($line -notmatch '"eventName"\s*:\s*"') { continue }
                try {
                    $entry = $line | ConvertFrom-Json
                    if ($entry.eventName -isnot [string] -or $entry.eventName -notin $allowed) { continue }
                    $t = ([datetimeoffset]$entry.timestamp).LocalDateTime
                    if ($t -lt $From -or $t -gt $Until) { continue }
                    $events.Add([pscustomobject]@{ Time=$t; Text="AlongDesk  $($entry.eventName)" })
                    $count++
                } catch { continue }
            }
        }
        if (!$count) { Write-Record '  Host 当前日志末 6000 行未找到匹配事件，可能已轮转或使用了其他账户。' }
    } catch { Write-Record "  Host 日志读取失败 $(Get-Failure $_)" }
    foreach ($line in (Get-EventAssessment $events)) { Write-Record $line -Show }
    Write-Record '---- 时间线明细 ----'
    foreach ($item in ($events | Sort-Object Time)) {
        Write-Record ('  {0:HH:mm:ss.fff}  {1}' -f $item.Time,$item.Text)
    }
}

# 只删除错误的 localhost 别名，保留同一行的其他主机名、注释和原字节编码。
function Repair-HostsText([string]$Text) {
    [regex]::Replace($Text, '(?m)^[ \t]*[^#\r\n]+', [Text.RegularExpressions.MatchEvaluator]{
        param($match)
        $tokens = $match.Value.Trim() -split '\s+'
        $ip = $null
        if ($tokens.Count -lt 2 -or ![Net.IPAddress]::TryParse($tokens[0],[ref]$ip) -or
            [Net.IPAddress]::IsLoopback($ip) -or $tokens -notcontains 'localhost') { return $match.Value }
        $kept = @($tokens | Where-Object { $_ -ne 'localhost' })
        if ($kept.Count -eq 1) { return '' }
        return ($kept -join ' ') + ' '
    })
}
function Get-HostsText {
    $bytes = [IO.File]::ReadAllBytes($hostsPath)
    $start = if ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) { 3 } else { 0 }
    $latin.GetString($bytes,0,$start) + (Repair-HostsText ($latin.GetString($bytes,$start,$bytes.Length-$start)))
}
function Confirm-Action($Prompt) {
    do {
        $answer = (Read-Host "$Prompt [Y 是 / N 否]").Trim()
        if ($answer -in 'Y','是','YES') { return $true }
        if ($answer -in 'N','否','NO','') { return $false }
    } while ($true)
}
$actions = [ordered]@{
    SystemFiles = '运行 SFC /scannow 修复 Windows 系统组件（扫描全部受保护的系统文件，可能需要重启）'
    Files = '用 Windows SFC 检查并修复四个远程桌面系统文件'
    ServiceDll = '备份服务配置并恢复系统 termsrv.dll 路径（重启生效）'
    Control = '重新注册系统远程桌面控件 mstscax.dll'
    Manual = '将 TermService 从禁用改为手动启动'
    Start = '启动 TermService（系统已允许远程访问时也会恢复普通 RDP 监听）'
    UmRdpService = '将设备重定向服务从禁用改为手动启动'
    SessionEnv = '将会话配置服务从禁用改为手动启动'
    Enable = '启用 Windows 子会话'
    Hosts = '备份 hosts，移除错误的 localhost 映射并刷新 DNS 缓存'
    Undo = '撤销子会话启用'
}
function Invoke-Change($Action) {
    $before = Get-EnvironmentState
    if ($Action -ne 'Undo' -and $Action -notin @(Get-RepairPlan $before)) { return }
    Write-Record ("{0:HH:mm:ss}  执行：{1}" -f (Get-Date),$actions[$Action])
    try {
        switch ($Action) {
            SystemFiles {
                & "$system\sfc.exe" /scannow | Out-Host
                Write-Record "SFC 退出码=$LASTEXITCODE"
                return
            }
            ServiceDll {
                $backup = [IO.Path]::ChangeExtension($report,'ServiceDll.reg.backup')
                & "$system\reg.exe" export 'HKLM\SYSTEM\CurrentControlSet\Services\TermService\Parameters' $backup | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'backup' }
                Write-Record '  原配置保存在同名 .ServiceDll.reg.backup 文件中，仅供本机恢复。'
                $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\TermService\Parameters',$true)
                try {
                    $key.SetValue('ServiceDll','%SystemRoot%\System32\termsrv.dll',[Microsoft.Win32.RegistryValueKind]::ExpandString)
                    if ($key.GetValue('ServiceDll') -ne "$system\termsrv.dll") { throw 'verification' }
                } finally { $key.Dispose() }
            }
            Control {
                $process = Start-Process -FilePath "$system\regsvr32.exe" -ArgumentList ('/s "' + $system + '\mstscax.dll"') -Wait -PassThru -WindowStyle Hidden
                if ($process.ExitCode -ne 0) { throw [ComponentModel.Win32Exception]::new($process.ExitCode) }
                if ((Get-EnvironmentState)['ActiveX 注册'] -ne $true) { throw 'verification' }
            }
            Hosts {
                $backup = [IO.Path]::ChangeExtension($report,'hosts.backup')
                $updated = Get-HostsText
                [IO.File]::Copy($hostsPath,$backup,$false)
                Write-Record '  原文件保存在同名 .hosts.backup 文件中，仅供本机恢复。'
                [IO.File]::WriteAllBytes($hostsPath,$latin.GetBytes($updated))
                & "$system\ipconfig.exe" /flushdns | Out-Null
                if ($LASTEXITCODE -ne 0 -or (Get-EnvironmentState).localhost -notmatch '^(::1|127\.)' -or
                    (Get-EnvironmentState).localhost -match '非回环') { throw 'verification' }
            }
            { $_ -in 'Manual','UmRdpService','SessionEnv' } {
                $svc = if ($Action -eq 'Manual') { 'TermService' } else { $Action }
                Write-Record "  原值 Disabled。还原命令：Set-Service -Name $svc -StartupType Disabled"
                Set-Service -Name $svc -StartupType Manual
                if ((Get-Service $svc).StartType -ne 'Manual') { throw 'verification' }
            }
            Start {
                if ($before.TermService -like '*Disabled*') { throw 'disabled' }
                Write-Record '  之前为 Stopped。启动只影响运行状态，未更改启动类型。为避免中断会话，不强停服务。'
                Start-Service -Name TermService
                if ((Get-Service TermService).Status -ne 'Running') { throw 'verification' }
            }
            Enable {
                Write-Record '  原值 False。若需还原，退出子会话后用本脚本的 -RestoreChildDisabled 参数。'
                Set-ChildState $true
                if (!(Get-ChildState)) { throw 'verification' }
            }
            Undo {
                if ((Test-ChildPresent) -or !(Get-ChildState)) { throw 'active or already off' }
                Set-ChildState $false
                if (Get-ChildState) { throw 'verification' }
            }
        }
        Write-Record "【已修复】$($actions[$Action])" -Show
    } catch {
        Write-Record "【异常】$($actions[$Action]) 失败 $(Get-Failure $_)" -Show
    }
}
function Write-Changes($Before,$After) {
    $changes = 0
    foreach ($key in $Before.Keys) {
        if ([string]$Before[$key] -ne [string]$After[$key]) {
            Write-Record "  $key  $($Before[$key]) → $($After[$key])"
            $changes++
        }
    }
    if (!$changes) { Write-Record '  所列配置与状态无变化。' }
}
function Invoke-Retest($Before) {
    Write-Section '请在 AlongDesk 主窗口重新连接一次，等待桌面出现或按钮恢复'
    $from = Get-Date
    $answer = Read-Host '返回这里输入 1 已进入桌面 / 2 仍失败 / 其他键跳过，按回车确认'
    $result = switch ($answer) { '1' {'已进入桌面'} '2' {'仍失败'} default {'未确认'} }
    Write-Record "用户复测反馈：$result" -Show
    Start-Sleep -Seconds 2
    Write-Timeline $from (Get-Date)
    Write-Record '---- 复测变化 ----'
    Write-Changes $Before (Get-EnvironmentState)
    return $answer
}
function Invoke-ComponentCheck {
    Write-Record '正在运行 Windows 系统文件检查，请等待完成。' -Show
    foreach ($file in $components) {
        Write-Record "  检查 $file" -Show
        try {
            & "$system\sfc.exe" "/scanfile=$system\$file" | Out-Host
            Write-Record "  $file SFC 退出码=$LASTEXITCODE"
        } catch { Write-Record "  $file SFC 调用异常 $(Get-Failure $_)" -Show }
    }
}


$lsa = 'HKLM:\SYSTEM\CurrentControlSet\Control\Lsa'
$backupKey = 'HKLM:\SOFTWARE\AlongDesk\ConnectionRecovery'
$legacyKey = 'HKLM:\SOFTWARE\AlongDeskConnectionCheck_v1'
$cli = 'local'
$script:policyTested=$false

function Invoke-DeskRpc([string]$Cli,[string]$Method,[hashtable]$Body=@{}) {
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $session=(Get-Process -Id $PID).SessionId
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.', "AlongDesk-$sid-$session",
        [IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect(800)
        $request=@{id=[guid]::NewGuid().ToString('N');method=$Method;params=$Body}
        $bytes=[Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json -Compress) + [Environment]::NewLine)
        $pipe.Write($bytes,0,$bytes.Length)
        $read=[IO.StreamReader]::new($pipe).ReadLineAsync()
        if (!$read.Wait(5000)) {throw 'timeout'}
        $reply=$read.Result | ConvertFrom-Json
        if (!$reply.ok -or $reply.id -ne $request.id) {throw 'Host unavailable'}
        $reply.result
    } finally { $pipe.Dispose() }
}

function Invoke-OneConnection($Before,[bool]$Manual,[int]$Timeout) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $check=Read-DeskStatus $cli
    if ($check.Instance -ne $Before.Instance -or $check.BlockedRoute -or $check.Connected -or $check.ChildPresent -or
        $check.Recovering -or $check.State -notin 'disconnected','error') {return 'failed'}
    $requested=Invoke-DeskRpc $cli session.connect @{route='rdp';prompt=$false;remember=$false;expectedInstance=$Before.Instance}
    if ($requested.sessionRoute -eq 'full' -or !$requested.connectionStartedAt -or $requested.instanceId -ne $Before.Instance) {return 'failed'}
    while ($timer.ElapsedMilliseconds -lt $Timeout) {
        $s=Read-DeskStatus $cli
        if ($s.BlockedRoute -or $s.Instance -ne $Before.Instance -or $s.Started -ne $requested.connectionStartedAt -or $s.State -in 'disconnected','error') {return 'failed'}
        if ($s.Live) {
            $history=Read-DeskEvents $cli $Before.Cursor $Before.Instance
            if ($history.truncated -or ($history.events.type -contains 'host.error')) {return 'failed'}
            return 'child_ready'
        }
        Start-Sleep -Milliseconds 500
    }
    'deadline'
}

function Invoke-DeskLocked([scriptblock]$Work) {
    $mutex=[Threading.Mutex]::new($false,'Global\AlongDeskClassicWindow')
    try {
        try { if (!$mutex.WaitOne(1500)) {throw 'policy busy'} } catch [Threading.AbandonedMutexException] {}
        try { & $Work } finally { $mutex.ReleaseMutex() }
    } finally { $mutex.Dispose() }
}

function Set-VerifiedValue($Name,$Value) {
    $key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Lsa',$true)
    try {
        if ($key.GetValueKind($Name) -ne 'DWord') { throw 'policy conflict' }
        if ($key.GetValue($Name) -eq $Value) {return}
        if ($key.GetValue($Name) -ne (1-$Value)) {throw 'policy conflict'}
        $key.SetValue($Name,[int]$Value,[Microsoft.Win32.RegistryValueKind]::DWord)
        if ($key.GetValue($Name) -ne $Value) {throw 'policy verification'}
    } finally { $key.Dispose() }
}

function Restore-OriginalPolicy($Saved) {
    $v=Read-DeskPolicyValues
    if ($Saved.ForceGuest -ne 1 -or $Saved.LimitBlankPasswordUse -notin 0,1) {throw 'invalid backup'}
    if ($v.ForceGuest -eq 0 -and $v.LimitBlankPasswordUse -eq 1) { Set-VerifiedValue ForceGuest 1 }
    $v=Read-DeskPolicyValues
    if ($v.ForceGuest -ne 1) {throw 'policy conflict'}
    if ($v.LimitBlankPasswordUse -ne $Saved.LimitBlankPasswordUse) {
        if ($v.LimitBlankPasswordUse -ne 1) {throw 'policy conflict'}
        Set-VerifiedValue LimitBlankPasswordUse $Saved.LimitBlankPasswordUse
    }
    $v=Read-DeskPolicyValues
    if ($v.ForceGuest -ne 1 -or $v.LimitBlankPasswordUse -ne $Saved.LimitBlankPasswordUse) {throw 'rollback incomplete'}
}

function Read-DeskBackup {
    $original=Get-ItemPropertyValue -LiteralPath $backupKey -Name Original -ErrorAction SilentlyContinue
    $old=Get-ItemPropertyValue -LiteralPath $legacyKey -Name Original -ErrorAction SilentlyContinue
    if ($old -and $original -and $old -ne $original) {throw 'conflicting backups'}
    if (!$original) { $original=$old }
    if (!$original) {return}
    if ($original -notin 'v1:1:0','v1:1:1') {throw 'invalid backup'}
    @{ForceGuest=1;LimitBlankPasswordUse=[int]$original.Substring(5)}
}

function Remove-DeskBackup {
    foreach ($key in $backupKey,$legacyKey) {
        if (Get-ItemPropertyValue -LiteralPath $key -Name Original -ErrorAction SilentlyContinue) {
            Remove-ItemProperty -LiteralPath $key -Name Original
        }
    }
}

function Save-DeskBackup($Saved) {
    if (Read-DeskBackup) {throw 'existing backup'}
    $store=[Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\AlongDesk\ConnectionRecovery')
    try {
        if ($null -ne $store.GetValue('Pending')) {throw 'recovery pending'}
        $before=Read-DeskPolicyValues
        if ($before.ForceGuest -ne 1 -or $before.LimitBlankPasswordUse -ne $Saved.LimitBlankPasswordUse) {throw 'policy changed'}
        $pending=@{id=$runId;mode="classic$Mode";before=$before;owner=$PID;started=(Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks}
        $json=$pending | ConvertTo-Json -Compress
        $store.SetValue('Pending',$json)
        $store.Flush()
        if ($store.GetValue('Pending') -ne $json) {throw 'backup verification'}
    } finally { $store.Dispose() }
}

function Complete-DeskChange([bool]$Commit) {
    $key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\AlongDesk\ConnectionRecovery',$true)
    try {
        if (!$key -or !$key.GetValue('Pending')) {if ($Commit) {throw 'expired'};return}
        $entry=$key.GetValue('Pending') | ConvertFrom-Json
        if ($entry.id -ne $runId -or $entry.mode -notin 'classicTemporary','classicPermanent') {throw 'transaction changed'}
        if ($Commit) {
            if (!(Test-ClassicApplied) -or $entry.mode -ne 'classicPermanent') {throw 'policy changed'}
            $backup="v1:1:$($entry.before.LimitBlankPasswordUse)"
            $key.SetValue('Original',$backup)
            $key.Flush()
            if ($key.GetValue('Original') -ne $backup) {throw 'backup verification'}
        } else {
            Restore-OriginalPolicy $entry.before
            if ($entry.mode -eq 'classicPermanent' -and $key.GetValue('Original') -eq "v1:1:$($entry.before.LimitBlankPasswordUse)") {
                $key.DeleteValue('Original')
            }
        }
        $key.DeleteValue('Pending')
        $key.Flush()
    } finally { if ($key) {$key.Dispose()} }
}

function Start-DeskWatcher {
    $code='$ErrorActionPreference="Stop";$lsa="HKLM:\SYSTEM\CurrentControlSet\Control\Lsa";'
    foreach ($fn in 'Read-DeskPolicyValues','Restore-OriginalPolicy','Set-VerifiedValue','Complete-DeskChange','Invoke-DeskLocked') {
        $code+='function '+$fn+' {'+(Get-Command $fn -CommandType Function).Definition+'}'+[Environment]::NewLine
    }
    $code+='$runId="'+$runId+'";$owner=Get-Process -Id '+$PID+';'
    $code+={
        $ready=[Threading.EventWaitHandle]::OpenExisting("Local\AlongDesk-$runId-ready")
        $done=[Threading.EventWaitHandle]::OpenExisting("Local\AlongDesk-$runId-done")
        $null=$ready.Set()
        $timer=[Diagnostics.Stopwatch]::StartNew()
        while (!$owner.HasExited -and $timer.Elapsed.TotalSeconds -lt 120) {
            if ($done.WaitOne(250)) {return}
        }
        for ($i=0;$i -lt 20;$i++) {
            try { Invoke-DeskLocked {Complete-DeskChange $false};return } catch {Start-Sleep -Milliseconds 250}
        }
    }.ToString()
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
    Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -PassThru -ArgumentList "-NoProfile -NonInteractive -EncodedCommand $encoded"
}

# Local, read-only probes. A missing value means the probe could not establish the answer.
function Read-DeskPolicyValues {
    $key=Get-Item -LiteralPath $lsa -ErrorAction Stop
    $values=[ordered]@{}
    foreach ($name in 'ForceGuest','LimitBlankPasswordUse') {
        $value=$key.GetValue($name)
        $values[$name]=if ($null -ne $value -and $key.GetValueKind($name) -eq 'DWord') { $value }
    }
    $values
}

function Get-DeskSmbActivity {
    $state=[ordered]@{inboundSessions=$null;outboundConnections=$null}
    try { $state.inboundSessions=@(Get-SmbSession -ErrorAction Stop).Count } catch { $state.inboundSessions=$null }
    try { $state.outboundConnections=@(Get-SmbConnection -ErrorAction Stop).Count } catch { $state.outboundConnections=$null }
    $state
}

function Get-DeskSharing {
    $state=[ordered]@{
        guestEnabled=$null; fileShares=$null; sharedPrinters=$null
        inboundSessions=$null; outboundConnections=$null
    }
    # Match the local built-in Guest even after it has been renamed.
    try {
        $guest=@(Get-CimInstance -ClassName Win32_UserAccount -Filter "LocalAccount = TRUE AND SID LIKE '%-501'" -Property Disabled -ErrorAction Stop)
        if ($guest.Count -eq 1 -and $guest[0].Disabled -is [bool]) { $state.guestEnabled=!$guest[0].Disabled }
    } catch { $state.guestEnabled=$null }
    try {
        $shares=Get-CimInstance -ClassName Win32_Share -Property Name,Type -ErrorAction Stop
        # Exclude default administrative shares, but include a user's hidden folder such as Photos$.
        $state.fileShares=@($shares | Where-Object {
            $_.Type -in 0,2147483648 -and $_.Name -notmatch '^(?:[A-Z]|ADMIN|IPC|PRINT)\$$'
        }).Count
    } catch { $state.fileShares=$null }
    try {
        $state.sharedPrinters=@(Get-CimInstance -ClassName Win32_Printer -Filter 'Local = TRUE AND Shared = TRUE' -Property Shared -ErrorAction Stop).Count
    } catch { $state.sharedPrinters=$null }
    $activity=Get-DeskSmbActivity
    $state.inboundSessions=$activity.inboundSessions
    $state.outboundConnections=$activity.outboundConnections
    [pscustomobject]$state
}

function Get-DeskSmbBlockReason($Sharing) {
    if ($Sharing.inboundSessions -gt 0 -or $Sharing.outboundConnections -gt 0) {
        return '当前有 SMB 连接。为避免干扰共享使用，请等连接结束后再操作。工具不会断开连接。'
    }
    if ($null -eq $Sharing.inboundSessions -or $null -eq $Sharing.outboundConnections) {
        return '无法确认 SMB 连接是否空闲，本次不写入。请用管理员权限复查。'
    }
}

function New-DeskPreview($Current,$Sharing,$RestoreTo=$null) {
    function DisplayValue($Value) { if ($null -eq $Value) {'未知'} else {[string]$Value} }
    $guest=if ($null -eq $Sharing.guestEnabled) {'未知'} elseif ($Sharing.guestEnabled) {'已启用'} else {'已禁用'}
    $hasShares=$Sharing.fileShares -gt 0 -or $Sharing.sharedPrinters -gt 0
    $incomplete=$null -in @($Sharing.guestEnabled,$Sharing.fileShares,$Sharing.sharedPrinters,
        $Sharing.inboundSessions,$Sharing.outboundConnections)
    $smbBlock=Get-DeskSmbBlockReason $Sharing
    $restoring=$null -ne $RestoreTo
    $supported=$Current.ForceGuest -in 0,1 -and $Current.LimitBlankPasswordUse -in 0,1
    $applicable=$supported -and ($restoring -or $Current.ForceGuest -eq 1)
    $changes=@()
    $backup=$null
    if ($applicable) {
        if ($restoring) {
            $target=$RestoreTo
            $order='ForceGuest','LimitBlankPasswordUse'
            $backup='两项原值回读通过后，删除本工具保存的备份。'
        } else {
            $target=@{LimitBlankPasswordUse=1;ForceGuest=0}
            $order='LimitBlankPasswordUse','ForceGuest'
            $backup='写入前先备份这两项原值，供失败回滚或日后用 -Restore 还原。'
        }
        $changes=@(foreach ($name in $order) {
            $to=$target[$name]
            $effect=if ($name -eq 'LimitBlankPasswordUse') {
                if ($to -eq 1) { '阻止空密码本地账户从网络或远程桌面登录，保留在电脑前直接登录的方式。' }
                else { '撤销空密码远程登录限制。其他策略允许时，空密码本地账户可能重新获得网络访问权限。' }
            } elseif ($to -eq 0) {
                '从统一映射到来宾改为按各自本地账户验证，让子会话有机会用本人身份通过网络验证。'
            } else {
                '使用本地账户的网络登录会映射到来宾。原来的子会话认证问题可能再次出现。'
            }
            [pscustomobject]@{parameter=$name;current=$Current[$name];target=$to;willChange=($Current[$name] -ne $to);effect=$effect}
        })
    }
    $lines=@(
        "【本机共享】内置来宾$guest，共享文件夹 $(DisplayValue $Sharing.fileShares) 个，共享打印机 $(DisplayValue $Sharing.sharedPrinters) 台。"
        "SMB 当前连接数　其他设备访问本机 $(DisplayValue $Sharing.inboundSessions)，本机访问其他设备 $(DisplayValue $Sharing.outboundConnections)。"
        if ($incomplete) { '有项目未能读取，未知项不能视为零或已禁用。' }
        if ($smbBlock) { $smbBlock }
        if (!$supported) {
            '策略值缺失、类型不符或超出已验证范围，不提供自动修改方案。'
        } elseif (!$applicable) {
            'ForceGuest 已为 0，当前按各自账户验证，无需执行来宾映射修复。'
        } else {
            if ($restoring) { '【还原预览】按备份恢复本机设置。' }
            else { '【修复预览】仅在确认故障并选择修复后执行，影响全机的本地账户。' }
            $backupLine="• ConnectionRecovery · Original　$backup"
            if (!$restoring) { $backupLine }
            foreach ($change in $changes) {
                $step=if ($change.willChange) { "$($change.current) → $($change.target)" } else { "$($change.current)（保持不变）" }
                "• $($change.parameter)  $step　$($change.effect)"
            }
            if ($restoring) { $backupLine }
            if ($changes.willChange -contains $true) {
                if ($Sharing.guestEnabled -and $hasShares) {
                    '【共享影响提醒】本机已启用来宾并提供共享。请特别留意依赖免密访问的设备。'
                } elseif ($hasShares -or $incomplete) { '【共享影响提醒】请核对其他设备访问本机的方式。' }
                else { '当前未发现自建文件共享或共享打印机，以下影响也适用于以后新增的共享。' }
                if (!$restoring) {
                    '手机、电视或其他电脑以前能免密访问的文件夹或打印机，可能需要本机账户和密码，否则可能无法访问。'
                } elseif ($Current.ForceGuest -ne $RestoreTo.ForceGuest) {
                    '原先按本人权限访问共享的设备可能改用来宾权限，甚至无法访问。'
                }
                '实际读写权限可能增加或减少，取决于现有权限设置。工具不删除文件或共享，不改权限表、来宾开关、本机 PIN 或访问 NAS 的凭据。'
            }
            if (!$restoring) {
                '永久修改（默认选中）仅在验证通过后保留，可用 -Restore 还原。临时修改也会短暂影响共享，在本次尝试结束后还原。验证失败会尝试回滚，取消不写入。'
            }
        }
    )
    [pscustomobject]@{sharing=$Sharing;incomplete=$incomplete;smbBlock=$smbBlock;changes=$changes;backup=$backup;message=($lines -join [Environment]::NewLine)}
}

function Get-DeskChangeReceipt($Preview,$FinalPolicy,[bool]$RolledBack=$false) {
    $lines=@(
        if ($RolledBack) { '【本次修复未保留】以下为回滚后的实际值。' }
        else { '【操作后核对】以下为实际回读值。' }
        foreach ($item in $Preview.changes) {
            $value=$FinalPolicy[$item.parameter]
            $expected=if ($RolledBack) { $item.current } else { $item.target }
            $detail=if ($null -eq $value) { '回读异常，请复查' }
                elseif ($value -ne $expected) { "当前为 $value，与预期 $expected 不符，请复查" }
                elseif (!$item.willChange) { "$value（保持不变）" }
                elseif ($RolledBack) { "$($item.current) → $($item.target) → $value（已还原）" }
                else { "$($item.current) → $value" }
            "• $($item.parameter)  $detail"
        }
    )
    $lines -join [Environment]::NewLine
}

# Pure decision rules for ONE correlated attempt. No live access or system changes.
function Get-AlongDeskConnectionPlan {
    [CmdletBinding()]
    param([Parameter(Mandatory)][hashtable]$Facts)

    $f = $Facts
    $guest = ($f.ForceGuest -eq 1 -and $f.LocalAccount -eq $true)
    $networkFailure = ($f.Event4625 -and $f.LogonType -eq 3 -and
        $f.Package -eq 'NTLM' -and $f.SubStatus -eq '0xC0000064' -and $f.SamePrincipal)
    $handshakeFailure = ($f.RdpCore226 -eq '0x8007052E' -and $f.ClientSslFailure)
    $auth = ($f.Accepted261 -and ($networkFailure -or $handshakeFailure))
    $ui = if ($f.UiHandleLost) { 'host_window_lost' } else { 'none' }

    function Plan([string]$Diagnosis,[string]$Action) {
        [pscustomobject]@{ diagnosis=$Diagnosis; action=$Action; secondary=$ui }
    }
    if ($f.RestorePending) { return Plan 'restore_pending' 'restore_and_verify' }
    if ($f.Ready -and $f.Connected -and $f.SameChild -and $f.ShellReady -and $f.PositiveSize) {
        return Plan 'ready' 'preserve_session'
    }
    if ($f.Ready -or $f.ChildPresent -or $f.Initializing) {
        return Plan 'existing_child_or_initializing' 'verify_existing_session'
    }
    if (!$f.Correlated -or $f.Truncated -or $f.InstanceChanged) {
        return Plan 'incomplete_evidence' 'collect_only'
    }
    if ($auth) {
        if (!$guest -or !$f.LocalLogonPassed) { return Plan 'authentication_failed' 'collect_only' }
        if ($f.UiHandleLost -or $f.Connected -or $f.Busy) {
            return Plan 'guest_mapping_suspected' 'preserve_evidence_wait_for_idle'
        }
        if ($f.AlreadyTried) { return Plan 'guest_mapping_suspected' 'stop_after_one_attempt' }
        if (!$f.SavedCredential) { return Plan 'guest_mapping_suspected' 'credential_required' }
        if (!$f.Authorized -or !$f.PolicyChecksPassed -or !$f.RollbackReady) {
            return Plan 'guest_mapping_suspected' 'report_only'
        }
        return Plan 'guest_mapping_suspected' 'choose_classic_mode'
    }
    if ($f.UiHandleLost) { return Plan 'host_window_lost' 'collect_only' }
    if ($f.Busy -or $f.Connected -or $f.WaitTimeout) {
        return Plan 'still_waiting' 'observe_current_attempt'
    }
    if ($f.Reason -eq 516 -and $f.TcpTimeout -and $f.Accepted261 -eq $false -and
        $f.ServerLogReadable -and $f.ListenerLate258) {
        return Plan 'listener_late_suspected' 'verify_listener_only'
    }
    return Plan 'unclassified' 'collect_only'
}

function Read-DeskEvents([string]$Cli,[long]$After=0,[string]$Instance='') {
    $through = $null
    $cut = $false
    $records = [Collections.Generic.List[object]]::new()
    do {
        $params=@{ after=$After; waitMs=0 }
        if ($Instance) { $params.instanceId=$Instance }
        $page=Invoke-DeskRpc $Cli event.read $params
        if (!$page.instanceId -or $null -eq $page.latest -or $null -eq $page.next) { throw 'invalid_page' }
        if (!$Instance) { $Instance=$page.instanceId }
        if ($Instance -ne $page.instanceId) { throw 'instance_changed' }
        if ($null -eq $through) { $through=[long]$page.latest }
        $cut=$cut -or $page.truncated
        foreach ($event in $page.events) {
            if ($event.sequence -le $After -or $event.sequence -gt $through) { continue }
            if ($event.type -notmatch '^(session\.|transport\.|display\.changed|host\.error|startup\.|auth\.saved)') {continue}
            $records.Add([ordered]@{ seq=$event.sequence; time=$event.time; type=$event.type
                state=$event.data.state; reason=$event.data.reason; code=$event.data.code })
        }
        if ($page.next -le $After -and $After -lt $through) { throw 'stalled_cursor' }
        $After=[long]$page.next
    } while ($After -lt $through)
    [pscustomobject]@{ instance=$Instance; cursor=$through; truncated=$cut; events=$records.ToArray() }
}

function Read-DeskStatus([string]$Cli) {
    $s=Invoke-DeskRpc $Cli session.status
    $id=0
    if (Test-ChildPresent) {
        [uint32]$id=0
        if (![AlongDeskDiagnostics.Wts]::WTSGetChildSessionId([ref]$id)) { throw 'wts unavailable' }
    }
    $blocked=$s.sessionRoute -eq 'full' -or $s.fullSessionActive -or $s.fullSignOutUncertain
    $same=($id -gt 0 -and $id -eq $s.childSessionId -and $id -ne $s.hostSessionId)
    $shell=$same -and [bool](Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $id)
    [pscustomobject]@{
        SessionRoute=$s.sessionRoute; FullSessionActive=[bool]$s.fullSessionActive; FullSignOutUncertain=[bool]$s.fullSignOutUncertain
        BlockedRoute=$blocked
        Started=$s.connectionStartedAt; Instance=$s.instanceId; PID=$s.hostProcessId; Parent=$s.hostSessionId; State=$s.state
        Connected=[bool]$s.connected; Ready=[bool]$s.ready; ChildPresent=[bool]($id -or $s.childSessionId)
        SameChild=$same; ShellReady=$shell; Width=$s.display.actualWidth; Height=$s.display.actualHeight
        PositiveSize=($s.display.actualWidth -gt 0 -and $s.display.actualHeight -gt 0)
        Interactive=[bool]$s.hostDesktopInteractive; SavedCredential=[bool]$s.auth.savedCredential
        Blank=$s.auth.blankPassword; Kind=$s.auth.accountKind; Restricted=[bool]$s.auth.passwordlessRestricted
        Recovering=[bool]($s.recoveryError -or $s.startupSettling); Cursor=$s.latestEvent
        Live=[bool](!$blocked -and $s.connected -and $s.ready -and $same -and $shell -and
            $s.display.actualWidth -gt 0 -and $s.display.actualHeight -gt 0)
    }
}

# All fields are reduced locally before output. Only server events in the paired window
# and the accepted listener's ActivityId can contribute a handshake error.
function Find-DeskAttempt([object[]]$Rows,[bool]$ServerLogReadable,[int]$LivePid=0) {
    $starts=@($Rows | Where-Object Kind -eq 'start' | Sort-Object Time -Descending)
    foreach ($start in $starts) {
        if (!$start.Activity -or ($LivePid -and $LivePid -ne $start.Pid)) {continue}
        $pre=@($Rows | Where-Object {
            $_.Kind -eq 'precheck' -and $_.Pid -eq $start.Pid -and $_.Time -le $start.Time -and
            $_.Time -ge $start.Time.AddSeconds(-20)
        })
        if (!$pre -and $LivePid -ne $start.Pid) {continue}
        $next=$starts | Where-Object Time -gt $start.Time | Sort-Object Time | Select-Object -First 1
        $end=$start.Time.AddSeconds(30)
        if ($next -and $next.Time -lt $end) {$end=$next.Time}
        $window=@($Rows | Where-Object {$_.Time -ge $start.Time -and $_.Time -lt $end})
        $cl=@($window | Where-Object {$_.Pid -eq $start.Pid -and $_.Activity -eq $start.Activity})
        $acc=@($window | Where-Object Kind -eq 'accept')
        if ($acc.Count -gt 1 -or $cl.Kind -contains 'connected') {
            return @{ Correlated=$false; Start=$start.Time; AmbiguousOrConnected=$true }
        }
        $hs=@($window | Where-Object {
            $_.Kind -eq 'handshake' -and $_.Activity -and $acc.Count -eq 1 -and
            $_.Activity -eq $acc[0].Activity -and $_.Pid -eq $acc[0].Pid -and $_.Time -ge $acc[0].Time
        })
        $late=@($window | Where-Object Kind -eq 'listen' | Sort-Object Time | Select-Object -First 1)
        $disc=$cl | Where-Object Kind -eq 'disconnect' | Select-Object -Last 1
        $bad=@($window | Where-Object {
            $_.Kind -eq 'network_unknown' -and $acc.Count -eq 1 -and $_.Time -ge $acc[0].Time -and
            $_.Time -lt $acc[0].Time.AddSeconds(2)
        })
        return @{
            Correlated=$true; Start=$start.Time; LocalLogonPassed=[bool]$pre.Count
            Accepted261=($acc.Count -eq 1); ServerLogReadable=$ServerLogReadable
            RdpCore226=if ($hs.Count) {'0x8007052E'}
            ClientSslFailure=($cl.Kind -contains 'ssl_failed')
            TcpTimeout=($cl.Kind -contains 'tcp_timeout'); Reason=$disc.Reason
            ListenerLate258=[bool]($late.Count -and $disc -and $late[0].Time -lt $disc.Time)
            Event4625=[bool]$bad.Count; SamePrincipal=[bool]$bad.Count
            LogonType=if ($bad.Count) {3}; Package=if ($bad.Count) {'NTLM'}
            SubStatus=if ($bad.Count) {'0xc0000064'}
        }
    }
    return @{Correlated=$false}
}

function Read-DeskHistory([datetime]$Since,[int]$LivePid) {
    $logs=@{
        client='TerminalServices-RDPClient'; manager='TerminalServices-RemoteConnectionManager'
        core='RemoteDesktopServices-RdpCoreTS'; security='Security'
    }
    $ids=@{client=@(1024,1025,1026,226);manager=@(258,261);core=@(139,226);security=@(4624,4625)}
    $rows=[Collections.Generic.List[object]]::new()
    $availability=@{}
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=$env:USERNAME
    try {
        $local=Get-LocalUser -SID $identity.User -ErrorAction Stop
        $principal=$local.Name
    } catch {}
    $now=Get-Date
    foreach ($source in 'client','manager','core','security') {
        $name=if ($source -eq 'security') {'Security'} else {"Microsoft-Windows-$($logs[$source])/Operational"}
        try {
            $channel=Get-WinEvent -ListLog $name -ErrorAction Stop
            if (!$channel.IsEnabled) {$availability[$source]='disabled'; continue}
            $filter=@{LogName=$name;StartTime=$Since;EndTime=$now;Id=$ids[$source]}
            $events=@(Get-WinEvent -FilterHashtable $filter -MaxEvents 4096 -ErrorAction Stop)
            $availability[$source]=if ($events.Count -eq 4096) {'bounded'} else {'ok'}
        } catch {
            $availability[$source]=if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') {'empty'} else {'unavailable'}
            continue
        }
        foreach ($e in $events) {
            $x=[xml]$e.ToXml()
            $d=@{}
            foreach ($v in $x.Event.EventData.Data) { if ($v.Name) {$d[$v.Name]=$v.InnerText} }
            $values=@($x.SelectNodes("//*[local-name()='UserData']//*[not(*)] | //*[local-name()='EventData']/*") | ForEach-Object InnerText)
            $row=@{Time=$e.TimeCreated; Pid=$e.ProcessId; Activity=[string]$e.ActivityId}
            if ($row.Activity -eq [guid]::Empty.ToString()) {$row.Activity=''}
            switch ("$source/$($e.Id)") {
                'client/1024' { if ($values -contains 'localhost') {$row.Kind='start'} }
                'client/1025' { $row.Kind='connected' }
                'client/1026' {
                    $row.Kind='disconnect'
                    if ($d.Value -match '^\d+$') {$row.Reason=[long]$d.Value}
                    elseif ($e.Properties.Count -gt 1 -and $e.Properties[1].Value -match '^\d+$') {
                        $row.Reason=[long]$e.Properties[1].Value
                    }
                }
                'client/226' {
                    if ($values -contains 'TcpEventConnectionTimeout') {$row.Kind='tcp_timeout'}
                    elseif ($values -match '^TsSslEvent.*Failed$') {$row.Kind='ssl_failed'}
                }
                'manager/258' { $row.Kind='listen' }
                'manager/261' { $row.Kind='accept' }
                { $_ -in 'core/139','core/226' } {
                    if (($e.Id -eq 139 -or $values -contains 'FEventHandshakeFailed') -and
                        ($values -match '^(0x8007052e|2147943726|-2147023570)$')) {$row.Kind='handshake'}
                }
                'security/4624' {
                    if ($d.LogonType -eq '2' -and $d.ProcessName -match '\\AlongDesk\.exe$' -and
                        $d.TargetUserSid -eq $identity.User.Value -and $d.ProcessId -match '^0x[0-9a-f]+$') {
                        $row.Pid=[Convert]::ToInt32($d.ProcessId.Substring(2),16)
                        $row.Kind='precheck'
                    }
                }
                'security/4625' {
                    if ($principal -and $d.TargetDomainName -eq $env:COMPUTERNAME -and $d.TargetUserName -eq $principal -and
                        $d.LogonType -eq '3' -and $d.AuthenticationPackageName -eq 'NTLM' -and
                        $d.Status -eq '0xc000006d' -and $d.SubStatus -eq '0xc0000064' -and
                        $d.IpAddress -in @('127.0.0.1','::1','-','',$null)) {$row.Kind='network_unknown'}
                }
            }
            if ($row.Kind) {$rows.Add([pscustomobject]$row)}
        }
    }
    $facts=Find-DeskAttempt -Rows $rows.ToArray() -ServerLogReadable ($availability.manager -eq 'ok') -LivePid $LivePid
    if ($availability.Values -contains 'bounded') { $facts.Truncated=$true }
    [pscustomobject]@{ Facts=$facts; Channels=$availability }
}

# The default is the highlighted choice, never implicit permission to change Windows.
function Select-DeskMode([string]$Requested, $Preview, [string]$Evidence, $UI=$Host.UI) {
    $message="诊断依据　$Evidence。"+[Environment]::NewLine+$Preview.message
    if ($Requested) {
        if ($Requested -notin 'Permanent','Temporary','Cancel') { throw 'Invalid repair mode' }
        if ($Requested -ne 'Cancel') { Write-Information $message -InformationAction Continue }
        return $Requested
    }
    $choices=[System.Management.Automation.Host.ChoiceDescription[]]@(
        [System.Management.Automation.Host.ChoiceDescription]::new('永久修改(&P)','仅验证成功后保留。可用 -Restore 恢复。')
        [System.Management.Automation.Host.ChoiceDescription]::new('临时修改(&T)','本次连接完成或失败后恢复。')
        [System.Management.Automation.Host.ChoiceDescription]::new('取消(&C)','不写入策略。')
    )
    $index=$UI.PromptForChoice('检测到来宾映射可能影响子会话登录',$message,$choices,0)
    if ($index -eq 0) {return 'Permanent'}
    if ($index -eq 1) {return 'Temporary'}
    'Cancel'
}

function Test-ClassicApplied {
    $key=Get-Item -LiteralPath $lsa
    return ($key.GetValueKind('ForceGuest') -eq 'DWord' -and $key.GetValue('ForceGuest') -eq 0 -and
        $key.GetValueKind('LimitBlankPasswordUse') -eq 'DWord' -and $key.GetValue('LimitBlankPasswordUse') -eq 1)
}
function Undo-DeskBackup {
    $b=Read-DeskBackup
    if (!$b) {throw 'No verified backup'}
    $key=Get-Item -LiteralPath $lsa
    $fg=$key.GetValue('ForceGuest')
    $blank=$key.GetValue('LimitBlankPasswordUse')
    if ($key.GetValueKind('ForceGuest') -ne 'DWord' -or $key.GetValueKind('LimitBlankPasswordUse') -ne 'DWord' -or
        !( (Test-ClassicApplied) -or ($fg -eq 1 -and ($blank -eq 1 -or $blank -eq $b.LimitBlankPasswordUse)) )) {
        throw 'Policy changed outside this tool; backup preserved'
    }
    $current=@{ForceGuest=$fg;LimitBlankPasswordUse=$blank}
    $preview=New-DeskPreview $current (Get-DeskSharing) $b
    Write-Information $preview.message -InformationAction Continue
    if ($preview.smbBlock) {throw $preview.smbBlock}
    Restore-OriginalPolicy $b
    Remove-DeskBackup
    $final=Read-DeskPolicyValues
    $receipt=Get-DeskChangeReceipt $preview $final
    Write-Information $receipt -InformationAction Continue
    [pscustomobject]@{restored=$true;original=$b;preview=$preview;finalPolicy=$final;receipt=$receipt}
}


function Assert-DeskTrial($Expected) {
    $pending=(Get-ItemPropertyValue -LiteralPath $backupKey -Name Pending) | ConvertFrom-Json
    $now=Read-DeskPolicyValues
    if ($pending.id -ne $runId -or $now.ForceGuest -ne 1 -or $now.LimitBlankPasswordUse -ne $Expected.LimitBlankPasswordUse) {
        throw 'policy changed'
    }
}

function Invoke-DeskPolicyTrial($Before,[bool]$Manual,[string]$Mode,$Saved,$Guard,$Expired,$Done,$Timer) {
    if ($Before.BlockedRoute) {throw 'Full session prevents Classic trial'}
    if ($Mode -notin 'Permanent','Temporary') {throw 'Invalid repair mode'}
    $commit=$false
    $begun=$false
    try {
        Invoke-DeskLocked {
            if ($Guard.HasExited -or $Expired.WaitOne(0) -or $Timer.Elapsed.TotalSeconds -gt 15) {throw 'guard unavailable'}
            Save-DeskBackup $Saved
        }
        $begun=$true
        Invoke-DeskLocked {
            Assert-DeskTrial $Saved
            Set-VerifiedValue LimitBlankPasswordUse 1
            Assert-DeskTrial @{LimitBlankPasswordUse=1}
            Set-VerifiedValue ForceGuest 0
            if (!(Test-ClassicApplied)) {throw 'policy verification'}
        }
        $outcome=Invoke-OneConnection $Before $Manual 75000
        if ($Mode -eq 'Permanent' -and $outcome -eq 'child_ready') {
            $final=Read-DeskStatus $cli
            $commit=(!$final.BlockedRoute -and $final.Instance -eq $Before.Instance -and $final.Ready -and $final.Live -and
                $Timer.Elapsed.TotalSeconds -lt 108 -and !$Guard.HasExited -and !$Expired.WaitOne(0))
        }
    } finally {
        if ($begun) {
            Invoke-DeskLocked {Complete-DeskChange $commit}
        }
        $null=$Done.Set()
    }
    [pscustomobject]@{outcome=$outcome;permanent=$commit;restored=!$commit}
}

function Assert-LocalPolicy {
    if ((Get-CimInstance Win32_ComputerSystem).PartOfDomain) {throw 'managed policy'}
    foreach ($path in 'SOFTWARE\Policies\Microsoft\Windows\System','SOFTWARE\Policies\Microsoft\Windows\Lsa',
        'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System') {
        foreach ($name in 'ForceGuest','LimitBlankPasswordUse') {
            if ($null -ne [Microsoft.Win32.Registry]::GetValue("HKEY_LOCAL_MACHINE\$path",$name,$null)) {throw 'managed policy'}
        }
    }
    try {
        if (Get-CimInstance -Namespace root\rsop\computer -ClassName RSOP_SecuritySettingNumeric -ErrorAction Stop |
            Where-Object KeyName -Match 'ForceGuest|LimitBlankPasswordUse') {throw 'managed policy'}
    } catch [Microsoft.Management.Infrastructure.CimException] {
        if ($_.Exception.StatusCode -notin 'InvalidNamespace','InvalidClass','NotFound') {throw}
    }
    if (Get-DeskSmbBlockReason (Get-DeskSmbActivity)) {throw 'SMB busy'}
}

function Invoke-DeskAssessment {
    $current=Read-DeskPolicyValues
    $sharing=Get-DeskSharing
    $backup=Read-DeskBackup
    $preview=New-DeskPreview $current $sharing $backup
    Write-Record $preview.message -Show
    Write-Record "ForceGuest=$($current.ForceGuest)  LimitBlankPasswordUse=$($current.LimitBlankPasswordUse)" -Show
    if ($Restore -or $backup) {
        if ($backup -and $admin -and !$WhatIfPreference -and ($Restore -or $Repair) -and !$preview.smbBlock -and
            (Confirm-Action '确认恢复备份的登录策略？')) {
            Assert-LocalPolicy
            Invoke-DeskLocked {
                if (Get-ItemPropertyValue -LiteralPath $backupKey -Name Pending -ErrorAction SilentlyContinue) {throw 'policy busy'}
                $result=Undo-DeskBackup
                Write-Record $result.receipt -Show
            }
        }
        if (!$backup) {Write-Record '未找到可还原的备份。' -Show}
        return
    }
    $before=$null
    try {$before=Read-DeskStatus $cli} catch {}
    if ($before.BlockedRoute) {
        Write-Record '【注意】Full 路线已选用、会话存活或注销未确认，跳过 RDP 经典认证试连。' -Show
        return
    }
    $facts=(Read-DeskHistory $started.AddMinutes(-$Minutes) ([int]$before.PID)).Facts
    $facts.ForceGuest=$current.ForceGuest
    $facts.LocalAccount=$before.Kind -in 'local','microsoft'
    $facts.SavedCredential=$before.SavedCredential
    $facts.ChildPresent=$before.ChildPresent
    $facts.Ready=$before.Ready
    $facts.Connected=$before.Connected
    $facts.ShellReady=$before.ShellReady
    $facts.PositiveSize=$before.PositiveSize
    $facts.SameChild=$before.SameChild
    $facts.Initializing=$before.State -in 'connecting','initializing'
    $plan=Get-AlongDeskConnectionPlan $facts
    Write-Record "关联结果 $($plan.diagnosis)　断开码 $($facts.Reason)　侦听接收 $($facts.Accepted261)　握手 $($facts.RdpCore226)　NTLM 4625 $($facts.Event4625)" -Show
    if (!$before.Interactive -or !$admin -or !$Repair -or $WhatIfPreference -or $preview.smbBlock -or !$preview.changes.Count -or
        $facts.Reason -eq 516 -or $facts.Truncated -or !$facts.LocalAccount -or !$before.SavedCredential -or $before.Blank -or
        $before.Restricted -or $before.Recovering -or $before.ChildPresent -or $before.Connected -or
        $before.State -notin 'disconnected','error') {return}
    $evidence=if ($plan.diagnosis -eq 'guest_mapping_suspected') {'本机预检成功，侦听器已接收且认证失败'}
        else {'检测到来宾映射，尚无充分证据确认关联。仅在已确认兼容问题时尝试'}
    $mode=Select-DeskMode '' $preview $evidence
    if ($mode -eq 'Cancel' -or !(Confirm-Action '确认修改并用已保存凭据复测一次？')) {return}
    Assert-LocalPolicy
    $now=Read-DeskStatus $cli
    if ($now.BlockedRoute -or $now.Instance -ne $before.Instance -or $now.Connected -or $now.ChildPresent -or $now.State -notin 'disconnected','error') {return}
    $runId=[guid]::NewGuid().ToString()
    $ready=[Threading.EventWaitHandle]::new($false,'ManualReset',"Local\AlongDesk-$runId-ready")
    $done=[Threading.EventWaitHandle]::new($false,'ManualReset',"Local\AlongDesk-$runId-done")
    $expired=[Threading.ManualResetEvent]::new($false)
    try {
        $guard=Start-DeskWatcher
        if (!$ready.WaitOne(8000)) {throw 'guard unavailable'}
        $result=Invoke-DeskPolicyTrial $now $false $mode $current $guard $expired $done ([Diagnostics.Stopwatch]::StartNew())
        Write-Record (Get-DeskChangeReceipt $preview (Read-DeskPolicyValues) $result.restored) -Show
        Write-Record "复测结果 $($result.outcome)" -Show
        $script:policyTested=$true
    } finally { $ready.Dispose(); $done.Dispose(); $expired.Dispose() }
}

function Get-FullRunTrust {
    $root=Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'AlongDesk'
    $trusted='S-1-5-18','S-1-5-32-544'
    $sid=[Security.Principal.SecurityIdentifier]
    $read=[int][Security.AccessControl.FileSystemRights]::ReadAndExecute -bor [int][Security.AccessControl.FileSystemRights]::Synchronize
    foreach ($dir in $root,(Join-Path $root 'FullRuns')) {
        try { $item=Get-Item -LiteralPath $dir -Force }
        catch [Management.Automation.ItemNotFoundException] {return '尚未创建'}
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {return '不可信'}
        $acl=Get-Acl -LiteralPath $dir
        $descriptor=[Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorBinaryForm(),0)
        if ($acl.GetOwner($sid).Value -notin $trusted -or $null -eq $descriptor.DiscretionaryAcl) {return '不可信'}
        foreach ($rule in $acl.GetAccessRules($true,$true,$sid)) {
            if ($rule.IdentityReference.Value -in $trusted) {continue}
            if ($rule.IdentityReference.Value -eq 'S-1-3-4' -and $rule.FileSystemRights -eq 'ReadPermissions') {continue}
            if ($rule.AccessControlType -ne 'Allow' -or ([int]$rule.FileSystemRights -band (-bnot $read))) {return '不可信'}
        }
    }
    '通过'
}

function Invoke-BundleProbe($Exe,$Argument) {
    $start=[Diagnostics.ProcessStartInfo]::new($Exe,$Argument)
    $start.WorkingDirectory=Split-Path -LiteralPath $Exe
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$start.RedirectStandardError=$true
    $p=[Diagnostics.Process]::Start($start)
    try {
        $output=$p.StandardOutput.ReadToEndAsync()
        $errors=$p.StandardError.ReadToEndAsync()
        if (!$p.WaitForExit(5000)) { $p.Kill(); throw 'Probe timeout' }
        [pscustomobject]@{Exit=$p.ExitCode; Text=$output.Result}
    } finally { $p.Dispose() }
}

function Write-RouteChecks {
    Write-Section '跨路线只读检查'
    $device=Get-NumberSetting 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device' 'DevicePasswordLessBuildVersion'
    Write-Record "Microsoft 账户登录限制 DevicePasswordLessBuildVersion = $device" -Show
    if ($device -eq 2) {
        Write-Record '【注意】仅允许 Windows Hello 可能影响 Microsoft 账户登录。请检查“账户 → 登录选项”或在诊断中心确认修改。本脚本不会改写此值。' -Show
    }
    try {
        $owner=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $count=0
        foreach ($key in 'SOFTWARE\AlongDesk\StartupRecovery','SOFTWARE\AlongDeskLab\HeadlessSession\StartupRecovery') {
            $journal=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($key)
            if ($journal) {
                try { if ($journal.GetValueNames() -contains $owner) { $count++ } }
                finally { $journal.Dispose() }
            }
        }
        Write-Record "当前账户启动项暂存记录 $count 项。登录期间可能正常，请在诊断中心核对所属进程。" -Show
    } catch { Write-Record '【读取失败】启动项暂存记录状态未知。' -Show }
    try { Write-Record "FullRuns 目录信任检查 $(Get-FullRunTrust)" -Show }
    catch { Write-Record '【读取失败】无法确认 FullRuns 权限。请勿放宽写权限。' -Show }

    # When embedded in the CMD, PSScriptRoot is empty. Never execute a probe from a caller-selected report folder.
    $dir=if ($PSScriptRoot) { $PSScriptRoot } elseif ($env:AD_DIAGNOSTIC_FILE) { Split-Path -LiteralPath $env:AD_DIAGNOSTIC_FILE }
    foreach ($program in 'alongdesk-worker.exe','alongdeskctl.exe') {
        $full=$program -eq 'alongdesk-worker.exe'
        $label=if ($full) {'Full 控制台与系统入口'} else {'WinPcmFork 音频插件'}
        if (!$dir -or !(Test-Path -LiteralPath (Join-Path $dir $program) -PathType Leaf)) {
            Write-Record "$label 未包含完整运行组件，跳过该项。" -Show
            continue
        }
        try {
            $exe=Join-Path $dir $program
            if ($full) {
                $probe=Invoke-BundleProbe $exe '--check-full-support'
                $note=switch ($probe.Exit) {
                    0 {'通过'} 30 {'缺少创建入口'} 31 {'缺少注销入口'} 60 {'需要从主控制台运行'}
                    70 {'无法加载 Full 组件'} 71 {'组件版本不兼容'} default {'无法确认支持情况'}
                }
                Write-Record "$label $note ($($probe.Exit))" -Show
            } else {
                $probe=Invoke-BundleProbe $exe 'audioPlugin.status'
                $reply=$probe.Text | ConvertFrom-Json
                if ($probe.Exit -ne 0 -or !$reply.ok -or !$reply.result) {throw 'Audio probe failed'}
                $a=$reply.result
                $fields=foreach ($name in 'installed','ready','busy','legacyInstalled','enhancementsEnabled','defaultMatches','attached','registered','hashesMatch') {
                    if ($a.$name -is [bool]) { "$name=$($a.$name)" }
                }
                Write-Record "$label $($fields -join '  ')" -Show
                if ($a.legacyInstalled) {Write-Record '【注意】存在旧版音效，重置或卸载可能中断播放和录音。' -Show}
                if ($false -eq $a.enhancementsEnabled) {Write-Record '【注意】请检查默认输出的音频增强。' -Show}
                if ($false -eq $a.defaultMatches) {Write-Record '【注意】输出设备已变化。保存工作并注销 Full 后再新建路由登录。' -Show}
            }
        } catch { Write-Record "【读取失败】$label 状态未知。" -Show }
    }
}

function Start-Assessment {
    Write-Record 'AlongDesk  环境诊断与修复' -Show
    Write-Record ("{0:yyyy-MM-dd HH:mm:ss zzz}   PowerShell {1}   管理员={2}" -f $started,$PSVersionTable.PSVersion,$admin)
    $initial = Get-EnvironmentState
    Write-Record "系统：$($initial.Windows)" -Show
    Write-Assessment $initial
    Write-RouteChecks
    Write-Timeline $started.AddMinutes(-$Minutes) $started
    Write-Snapshot $initial
    Write-ComponentFingerprints
    if (!$RestoreChildDisabled) { Invoke-DeskAssessment }
    if ($Restore -or $script:policyTested) { return }
    if ($WhatIfPreference -or (!$Repair -and !$RestoreChildDisabled) -or !$admin) {
        foreach ($step in (Get-RepairPlan $initial)) { Write-Record "可修复：$($actions[$step])" -Show }
        Write-Record '只读检查完成。' -Show
        return
    }
    if ($RestoreChildDisabled) {
        if (Confirm-Action '将子会话开关恢复为关闭？') { Invoke-Change Undo }
        return
    }
    $current = $initial
    $attempted = $false
    $filesOffered = $false
    foreach ($step in $actions.Keys) {
        if ($step -notin @(Get-RepairPlan $current)) { continue }
        if ($step -in 'Files','SystemFiles') { $filesOffered = $true }
        if (!(Confirm-Action "是否$($actions[$step])？")) {
            Write-Record "已跳过：$($actions[$step])"
            continue
        }
        $attempted = $true
        if ($step -eq 'Files') { Invoke-ComponentCheck } else { Invoke-Change $step }
        $current = Get-EnvironmentState
    }
    if ($attempted) {
        Write-Section '修复后复查'
        Write-Assessment $current
        Write-Changes $initial $current
    }
    if (!(Confirm-Action '现在测试一次 AlongDesk 连接？')) { return }
    $result = Invoke-Retest $current
    if ($result -eq '2' -and !$filesOffered -and (Confirm-Action "是否$($actions.Files)？")) {
        Invoke-ComponentCheck
        Write-ComponentFingerprints
        $current = Get-EnvironmentState
        Write-Assessment $current
        $result = Invoke-Retest $current
    }
    if ($result -eq '1') { Write-Record '【正常】已进入桌面。' -Show }
    if ($result -eq '2') { Write-Record '【异常】仍无法进入桌面。请将本次 TXT 报告发给开发者。' -Show }
}
try { Start-Assessment }
catch {
    Write-Record "流程中断 $(Get-Failure $_)，请先检查已记录的操作。" -Show
    throw '诊断流程未完成。'
}
finally { Write-Host "报告已保存，仅分享 TXT 文件。" -ForegroundColor Cyan }
