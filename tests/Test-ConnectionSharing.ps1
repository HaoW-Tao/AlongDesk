#Requires -RunAsAdministrator
# Offline fixtures only. No registry, network, printer, account or Host access.
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Import-ConnectionFixtures.ps1"
$script:checks=0
function Confirm-Case([bool]$Passed,[string]$Name) {
    if (!$Passed) { throw "FAILED $Name" }
    $script:checks++
}

function Get-CimInstance {
    [CmdletBinding()]param($ClassName,$Filter,$Property)
    if ($script:fail -contains $ClassName) { throw 'private error' }
    switch ($ClassName) {
        Win32_UserAccount {
            if ($Filter -ne "LocalAccount = TRUE AND SID LIKE '%-501'") {throw 'bad account filter'}
            $script:accounts
        }
        Win32_Share { $script:folders }
        Win32_Printer {
            if ($Filter -ne 'Local = TRUE AND Shared = TRUE') {throw 'bad printer filter'}
            $script:printers
        }
        default { throw 'unexpected query' }
    }
}
function Get-SmbSession {
    [CmdletBinding()]param()
    if ($script:fail -contains 'in') {throw 'private error'}
    $script:incoming
}
function Get-SmbConnection {
    [CmdletBinding()]param()
    if ($script:fail -contains 'out') {throw 'private error'}
    $script:outgoing
}
$script:fail=@()
$script:accounts=@(@{Name='private-renamed';Disabled=$false})
$script:folders=@(
    @{Name='C$';Type=2147483648},@{Name='ADMIN$';Type=0},@{Name='IPC$';Type=2147483651},
    @{Name='print$';Type=0},@{Name='private-queue';Type=1},@{Name='private-ipc';Type=3}
)
$script:printers=@()
$script:incoming=@()
$script:outgoing=@()
$original=@{ForceGuest=1;LimitBlankPasswordUse=0}
$classic=@{ForceGuest=0;LimitBlankPasswordUse=1}
$protected=@{ForceGuest=1;LimitBlankPasswordUse=1}
$empty=Get-DeskSharing
Confirm-Case ($empty.guestEnabled -eq $true -and $empty.fileShares -eq 0 -and $empty.sharedPrinters -eq 0) 'renamed Guest and system shares'
$report=New-DeskPreview $original $empty
Confirm-Case (!$report.incomplete -and !$report.smbBlock -and $report.message -match '未发现自建') 'idle and no user shares'
$script:folders+=@(@{Name='private-folder';Type=0},@{Name='private-hidden$';Type=2147483648})
$script:printers=@(@{Name='private-printer'})
$shared=Get-DeskSharing
$repair=New-DeskPreview $original $shared
Confirm-Case ($shared.fileShares -eq 2 -and $shared.sharedPrinters -eq 1) 'custom hidden and normal shares, printer counted separately'
Confirm-Case ($repair.message -match '已启用来宾并提供共享' -and $repair.message -match '免密' -and $repair.message -match '可能增加或减少') 'Guest and sharing warning'
Confirm-Case (($repair.changes.parameter -join ',') -eq 'LimitBlankPasswordUse,ForceGuest' -and ($repair.changes.target -join ',') -eq '1,0') 'ordered targets'
Confirm-Case ($repair.changes[0].effect -match '空密码' -and $repair.changes[1].effect -match '本人身份' -and
    $repair.message -match '(?s)Original.*LimitBlankPasswordUse.*ForceGuest') 'effects and backup explained in write order'
Confirm-Case ($repair.message -match '永久修改（默认选中）' -and $repair.message -match '临时修改' -and $repair.message -match '取消不写入') 'all choices explained'
$skip=New-DeskPreview $protected $shared
Confirm-Case (!$skip.changes[0].willChange -and $skip.changes[1].willChange -and $skip.message -match '1（保持不变）') 'protected already'
Confirm-Case ((New-DeskPreview $classic $shared).changes.Count -eq 0) 'classic already'
Confirm-Case ((New-DeskPreview @{ForceGuest=0;LimitBlankPasswordUse=0} $shared).changes.Count -eq 0) 'no stand-alone blank-password change'
foreach ($invalid in @(@{ForceGuest=1},@{LimitBlankPasswordUse=0},@{ForceGuest=1;LimitBlankPasswordUse=3})) {
    $p=New-DeskPreview $invalid $shared
    Confirm-Case (!$p.changes.Count -and !$p.backup -and $p.message -match '不提供自动修改') 'unsupported policy'
}
$script:accounts=@(@{Disabled=$true})
$script:folders=@()
$printer=New-DeskPreview $original (Get-DeskSharing)
Confirm-Case ($printer.sharing.guestEnabled -eq $false -and $printer.message -match '共享影响提醒' -and $printer.message -notmatch '已启用来宾') 'printer only, guest off'
$script:accounts=@()
Confirm-Case ($null -eq (Get-DeskSharing).guestEnabled) 'missing local Guest is unknown'
$script:incoming=@(@{Name='private-in'})
$script:outgoing=@(@{Name='private-out'},@{Name='private-out-2'})
$active=New-DeskPreview $original (Get-DeskSharing)
Confirm-Case ($active.sharing.inboundSessions -eq 1 -and $active.sharing.outboundConnections -eq 2 -and $active.smbBlock -match '不会断开') 'different SMB directions'
Confirm-Case ((Get-DeskSmbBlockReason @{inboundSessions=0;outboundConnections=1}) -match '当前有') 'outbound alone blocks'
Confirm-Case ((Get-DeskSmbBlockReason @{inboundSessions=1;outboundConnections=0}) -match '当前有') 'inbound alone blocks'
$script:incoming=@()
$script:outgoing=@()
$script:fail=@('Win32_Share','Win32_Printer','Win32_UserAccount')
$partial=New-DeskPreview $original (Get-DeskSharing)
Confirm-Case ($partial.incomplete -and !$partial.smbBlock -and $partial.message -match '共享文件夹 未知' -and $null -eq $partial.sharing.sharedPrinters) 'optional probe errors do not become zero or new blockers'
$script:fail+=@('in','out')
$unknown=New-DeskPreview $original (Get-DeskSharing)
Confirm-Case ($unknown.smbBlock -match '无法确认' -and $null -eq $unknown.sharing.inboundSessions -and $null -eq $unknown.sharing.outboundConnections) 'unverified SMB activity'
Confirm-Case ((@($repair,$active,$unknown) | ConvertTo-Json -Depth 8) -notmatch 'private') 'no identifiers or raw errors'
$script:fail=@()

$undo=New-DeskPreview $classic $shared $original
Confirm-Case (($undo.changes.parameter -join ',') -eq 'ForceGuest,LimitBlankPasswordUse' -and ($undo.changes.target -join ',') -eq '1,0') 'restore order'
Confirm-Case ($undo.message -match '(?s)ForceGuest.*LimitBlankPasswordUse.*撤销空密码.*删除本工具保存的备份' -and
    $undo.message -notmatch '默认选中') 'restore order and risk'
Confirm-Case ((New-DeskPreview $classic $shared $protected).message -notmatch '撤销空密码') 'restore does not always weaken protection'
Confirm-Case ((Get-DeskChangeReceipt $repair $original $true) -match '1 → 0 → 1（已还原）') 'temporary receipt'
Confirm-Case ((Get-DeskChangeReceipt $skip $classic) -match '1（保持不变）') 'unchanged receipt'
Confirm-Case ((Get-DeskChangeReceipt $repair $original) -match '与预期') 'unexpected final value'

$ui=[pscustomobject]@{choice=0;defaultIndex=-1;message='';labels=''}
$ui | Add-Member ScriptMethod PromptForChoice {
    param($caption,$message,$choices,$index)
    $this.defaultIndex=$index
    $this.message=$message
    $this.labels=$choices.Label -join ','
    $this.choice
}
foreach ($name in 'Permanent','Temporary','Cancel') {
    Confirm-Case ((Select-DeskMode '' $repair fixture $ui) -eq $name) "prompt $name"
    $ui.choice++
}
Confirm-Case ($ui.defaultIndex -eq 0 -and $ui.labels -match '^永久修改' -and $ui.message.Contains($repair.message)) 'default and full preview'
$messages=@(Select-DeskMode Permanent $repair fixture 6>&1)
Confirm-Case ($messages.Count -eq 2 -and $messages[0].ToString().Contains($repair.message) -and $messages[1] -eq 'Permanent') 'preselected mode shows the preview'

# Fake the registry reads and both mutations in the restore path.
$lsa='fixture'
$script:policy=$classic
$script:kind='DWord'
function Get-Item {
    [CmdletBinding()]param($LiteralPath)
    if ($LiteralPath -ne 'fixture') {throw 'unexpected path'}
    $key=[pscustomobject]@{}
    $key | Add-Member ScriptMethod GetValue {param($name) $script:policy[$name]}
    $key | Add-Member ScriptMethod GetValueKind {param($name) $script:kind}
    $key
}
function Read-DeskBackup { $original }
function Restore-OriginalPolicy($Saved) { $script:policy=$Saved }
function Remove-DeskBackup { $script:removed=$true }
$script:removed=$false
$restored=Undo-DeskBackup 6>$null
Confirm-Case ($restored.restored -and $script:removed -and $restored.finalPolicy.ForceGuest -eq 1 -and $restored.receipt -match '1 → 0') 'restore preview and readback'
$script:policy=$classic
$script:removed=$false
$script:incoming=@(@{Name='private-in'})
try { $null=Undo-DeskBackup 6>$null; throw 'not caught' }
catch { Confirm-Case ($_.Exception.Message -match '当前有 SMB' -and !$script:removed -and $script:policy.ForceGuest -eq 0) 'SMB active before restore' }
$script:kind='String'
Confirm-Case ((New-DeskPreview (Read-DeskPolicyValues) $shared).changes.Count -eq 0) 'non-DWORD values'
"PASS $script:checks sharing, preview and restore checks (offline only)"
