#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Import-ConnectionFixtures.ps1"
$script:passed = 0
function Check-Decision($Base,$Overrides,$Expected) {
    $f=$Base.Clone()
    foreach ($key in $Overrides.Keys) { $f[$key]=$Overrides[$key] }
    $result = Get-AlongDeskConnectionPlan $f
    if ($result.action -ne $Expected) { throw "Expected $Expected, got $($result.action)" }
    $script:passed++
}
$cold = @{ Correlated=$true; Reason=516; TcpTimeout=$true; ServerLogReadable=$true
           Accepted261=$false; ListenerLate258=$true; Authorized=$true; SavedCredential=$true }
Check-Decision $cold @{} verify_listener_only
Check-Decision $cold @{AlreadyTried=$true} verify_listener_only
Check-Decision $cold @{ServerLogReadable=$false} collect_only
Check-Decision $cold @{Accepted261=$true} collect_only
Check-Decision $cold @{Accepted261=$null} collect_only
Check-Decision $cold @{ListenerLate258=$false} collect_only
Check-Decision $cold @{WaitTimeout=$true} observe_current_attempt
$warm = @{ Correlated=$true; Accepted261=$true; LocalLogonPassed=$true; LocalAccount=$true
           RdpCore226='0x8007052E'; ClientSslFailure=$true; ForceGuest=1; Authorized=$true
           PolicyChecksPassed=$true; RollbackReady=$true; SavedCredential=$true }
Check-Decision $warm @{} choose_classic_mode
Check-Decision $warm @{UiHandleLost=$true;SavedCredential=$false} preserve_evidence_wait_for_idle
Check-Decision $warm @{ForceGuest=0} collect_only
Check-Decision $warm @{LocalLogonPassed=$false} collect_only
Check-Decision $warm @{ClientSslFailure=$false} collect_only
Check-Decision $warm @{AlreadyTried=$true} stop_after_one_attempt
Check-Decision $warm @{SavedCredential=$false} credential_required
Check-Decision $warm @{PolicyChecksPassed=$false} report_only
Check-Decision $warm @{Authorized=$false} report_only
Check-Decision $warm @{RollbackReady=$false} report_only
Check-Decision $warm @{InstanceChanged=$true} collect_only
Check-Decision $warm @{Truncated=$true} collect_only
Check-Decision $warm @{Correlated=$false} collect_only
Check-Decision $warm @{ChildPresent=$true} verify_existing_session
$ntlm=$warm.Clone()
$ntlm.Remove('RdpCore226')
$ntlm += @{Event4625=$true; LogonType=3; Package='NTLM'; SubStatus='0xc0000064'; SamePrincipal=$true}
Check-Decision $ntlm @{} choose_classic_mode
Check-Decision $ntlm @{SubStatus='0xc000006a'} collect_only
Check-Decision $ntlm @{SamePrincipal=$false} collect_only
Check-Decision $ntlm @{LogonType=2} collect_only
$ok=@{Ready=$true;Connected=$true;SameChild=$true;ShellReady=$true;PositiveSize=$true;LogonNotice=-2}
Check-Decision $ok @{} preserve_session
Check-Decision $ok @{ShellReady=$false} verify_existing_session
Check-Decision $ok @{RestorePending=$true} restore_and_verify
"PASS $script:passed decisions (offline only)"
