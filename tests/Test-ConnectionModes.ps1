#Requires -RunAsAdministrator
# Only use in-memory fakes; never launch a client, change Windows or contact a server.
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Import-ConnectionFixtures.ps1"
$script:checks=0
function Confirm-Case([bool]$Passed,[string]$Name) {
    if (!$Passed) {throw "FAILED $Name"}
    $script:checks++
}
function New-Row($Kind,$Offset,$Process,$Activity,$Reason=$null) {
    [pscustomobject]@{Kind=$Kind;Time=([datetime]'2026-12-20 23:30:21').AddMilliseconds($Offset)
      Pid=$Process;Activity=$Activity;Reason=$Reason}
}
$initial=@((New-Row precheck -774 5 ''),(New-Row start 0 5 client))
$cold=$initial+@((New-Row listen 2885 7 server),(New-Row tcp_timeout 16034 5 client),(New-Row disconnect 16035 5 client 516))
$warm=$initial+@((New-Row accept 40 7 server),(New-Row handshake 192 7 server),(New-Row ssl_failed 193 5 client))
$f=Find-DeskAttempt $cold $true
Confirm-Case ($f.TcpTimeout -and $f.ListenerLate258 -and $f.Reason -eq 516 -and !$f.Accepted261) 'cold'
$f=Find-DeskAttempt $warm $true
Confirm-Case ($f.Accepted261 -and $f.ClientSslFailure -and $f.RdpCore226 -eq '0x8007052E') 'warm'
$warm[3].Activity='other'
Confirm-Case (!(Find-DeskAttempt $warm $true).RdpCore226) 'foreign activity'
Confirm-Case (!(Find-DeskAttempt ($warm+@(New-Row connected 245 5 client)) $true).Correlated) 'already connected'
Confirm-Case (!(Find-DeskAttempt ($warm+@(New-Row accept 60 6 another)) $true).Correlated) 'ambiguous'
function Invoke-DeskRpc($Cli,$Method,$Body) {
    if ($Cli -ne 'mock' -or $Method -ne 'event.read') {throw 'unexpected request'}
    $last=[Math]::Min(68,$Body.after+32)
    $events=foreach ($seq in ($Body.after+1)..$last) {
        [pscustomobject]@{sequence=$seq;type='session.state';data=@{state='connecting';message='DO NOT KEEP'}}
    }
    [pscustomobject]@{instanceId=if($script:swap -and $Body.after){'b'}else{'a'}
      next=$last;latest=if($Body.after){68}else{65};truncated=$false;events=$events}
}
$batch=Read-DeskEvents mock
Confirm-Case ($batch.cursor -eq 65 -and $batch.events.Count -eq 65 -and ($batch | ConvertTo-Json -Depth 7) -notmatch 'DO NOT KEEP') 'event pages and redaction'
$script:swap=$true
try { $null=Read-DeskEvents mock;throw 'not caught' } catch {Confirm-Case ($_.Exception.Message -eq 'instance_changed') 'instance swap'}
$preview=@{message='offline'}
Confirm-Case ((Select-DeskMode Cancel $preview fixture) -eq 'Cancel') 'cancel'
Confirm-Case ((Select-DeskMode Temporary $preview fixture 6>$null) -eq 'Temporary') 'explicit temporary'
Confirm-Case ((Select-DeskMode Permanent $preview fixture 6>$null) -eq 'Permanent') 'explicit permanent'
# Substitute all side-effecting functions before testing the transaction.
function Assert-DeskTrial {}
function Invoke-DeskLocked($Work) { & $Work }
function Complete-DeskChange($Commit) { if (!$Commit) { Restore-OriginalPolicy; Remove-DeskBackup } }
function Save-DeskBackup($Saved) { $script:backup=$true }
function Remove-DeskBackup { $script:backup=$false }
function Set-VerifiedValue($Name,$Value) { $script:steps+="$Name=$Value" }
function Restore-OriginalPolicy($Saved) { $script:steps+='restore' }
function Test-ClassicApplied {return $true}
# Exercise the real route guard and RPC request with a fixture, before replacing the trial for rollback cases.
& {
    foreach ($fn in [scriptblock]::Create($source).Ast.EndBlock.Statements) {
        if ($fn -is [Management.Automation.Language.FunctionDefinitionAst] -and $fn.Name -in 'Read-DeskStatus','Invoke-OneConnection') {
            . ([scriptblock]::Create($fn.Extent.Text))
        }
    }
    function Test-ChildPresent { $false }
    $fixture=@{sessionRoute='rdp';instanceId='first';state='error';fullSessionActive=$false;fullSignOutUncertain=$false}
    $calls=[Collections.Generic.List[object]]::new()
    function Invoke-DeskRpc($Cli,$Method,$Body) {
        if ($Method -eq 'session.status') {return [pscustomobject]$fixture}
        if ($Method -ne 'session.connect') { throw 'unexpected RPC' }
        $calls.Add($Body)
    }
    foreach ($field in 'sessionRoute','fullSessionActive','fullSignOutUncertain') {
        $original=$fixture[$field]
        $fixture[$field]=if ($field -eq 'sessionRoute') {'full'} else {$true}
        $before=Read-DeskStatus mock
        $null=Invoke-OneConnection $before $false 10
        Confirm-Case ($before.BlockedRoute -and !$calls.Count) "no Classic trial for $field"
        $fixture[$field]=$original
    }
    $null=Invoke-OneConnection (Read-DeskStatus mock) $false 10
    Confirm-Case ($calls.Count -eq 1 -and $calls[0].route -eq 'rdp' -and $calls[0].expectedInstance -eq 'first') 'explicit RDP trial'
}
function Invoke-OneConnection { if ($script:trial -eq 'throw') {throw 'lost handle'}; $script:trial }
function Read-DeskStatus { [pscustomobject]@{Instance='first';Ready=$true;Live=$true} }
$g=[pscustomobject]@{HasExited=$false}
$x=[Threading.ManualResetEvent]::new($false)
$d=[Threading.ManualResetEvent]::new($false)
foreach ($choice in 'Permanent','Temporary','Cancel') {
    foreach ($trialName in 'child_ready','throw','deadline','failed') {
        $script:trial=$trialName
        $script:steps=@()
        $script:backup=$false
        $null=$d.Reset()
        try {
            $result=Invoke-DeskPolicyTrial @{Instance='first'} $false $choice @{} $g $x $d ([Diagnostics.Stopwatch]::StartNew())
        } catch {
            if ($choice -ne 'Cancel' -and $_.Exception.Message -ne 'lost handle') {throw}
        }
        $commit=($choice -eq 'Permanent' -and $script:trial -eq 'child_ready')
        $expect=if ($choice -eq 'Cancel') {''} elseif ($commit) {'LimitBlankPasswordUse=1,ForceGuest=0'} else {'LimitBlankPasswordUse=1,ForceGuest=0,restore'}
        Confirm-Case (($script:steps -join ',') -eq $expect -and $script:backup -eq $commit -and
            $d.WaitOne(0) -eq ($choice -ne 'Cancel')) "$choice $script:trial"
    }
}
$x.Dispose()
$d.Dispose()
"PASS $script:checks evidence and transaction scenarios (offline only)"
