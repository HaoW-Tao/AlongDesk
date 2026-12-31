#Requires -Version 7.0
# Only the fixed renderer runs in Session 0. The console sender owns FFplay
# and the media path. Both sides use the same administrator account.
[CmdletBinding(DefaultParameterSetName='Play')]
param(
    [Parameter(Position=0,ParameterSetName='Play')][string]$Media,
    [Parameter(ParameterSetName='Play')][switch]$ChooseFile,
    [Parameter(ParameterSetName='Play')][string]$FFplay='ffplay.exe',
    [Parameter(ParameterSetName='Play')][Parameter(ParameterSetName='Mixer')][string]$Log,
    [Parameter(Mandatory,ParameterSetName='Mixer')][ValidatePattern('^[a-f0-9]{32}$')][string]$Mixer,
    [Parameter(Mandatory,ParameterSetName='Mixer')][ValidateRange(1,2147483647)][int]$OwnerPid,
    [Parameter(Mandatory,ParameterSetName='Receive')][ValidatePattern('^[a-f0-9]{32}$')][string]$Key,
    [Parameter(Mandatory,ParameterSetName='Receive')][ValidateRange(1,2147483647)][int]$Sender,
    [Parameter(Mandatory,ParameterSetName='Receive')][ValidatePattern('^[A-F0-9]{64}$')][string]$Hash
)
$ErrorActionPreference='Stop'
function Get-RelayDigest([string]$File) {
    $algorithm=[Security.Cryptography.SHA256]::Create()
    $stream=$null
    try {
        $stream=[IO.File]::OpenRead($File)
        return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','')
    } finally {
        if($stream){$stream.Dispose()}
        $algorithm.Dispose()
    }
}
$dir=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\out\Audio'))
$hostExe=Join-Path $dir 'AudioRelay.exe'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
$admin=([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$pwsh=Join-Path $PSHOME 'pwsh.exe'
if(![Environment]::Is64BitProcess){throw 'Requires 64-bit PowerShell 7.'}
if(!$admin){
    if($PSCmdlet.ParameterSetName -eq 'Receive'){throw 'The renderer must be started by the elevated player.'}
    $start=[Diagnostics.ProcessStartInfo]::new($pwsh)
    $start.UseShellExecute=$true
    $start.Verb='runas'
    $start.WindowStyle='Hidden'
    $start.WorkingDirectory=$PWD.ProviderPath
    foreach($arg in '-NoProfile','-STA','-File',$PSCommandPath){$start.ArgumentList.Add($arg)}
    foreach($entry in $PSBoundParameters.GetEnumerator()){
        $switch=$entry.Value -is [switch]
        if($switch -and !$entry.Value){continue}
        $start.ArgumentList.Add("-$($entry.Key)")
        if(!$switch){$start.ArgumentList.Add([string]$entry.Value)}
    }
    $playerProcess=[Diagnostics.Process]::Start($start)
    try {$playerProcess.WaitForExit(); exit $playerProcess.ExitCode}
    finally {$playerProcess.Dispose()}
}
if($PSCmdlet.ParameterSetName -eq 'Receive'){
    $process=Get-Process -Id $Sender
    if(!$process.SessionId -or $process.Path -ne $hostExe){throw 'Unexpected sender.'}
    $task="AlongDesk-Render-$Key"
    $work=Join-Path $env:ProgramFiles $task
    $image=Join-Path $work 'AudioRelay.exe'
    $created=$false
    $registered=$false
    $code=1
    try {
        if(Test-Path -LiteralPath $work){throw 'Duplicate relay directory.'}
        $acl=New-Object System.Security.AccessControl.DirectorySecurity
        $acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
        $folder=[IO.DirectoryInfo]::new($work)
        [IO.FileSystemAclExtensions]::Create($folder,$acl)
        if($folder.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected relay directory.'}
        $created=$true
        [IO.File]::Copy($hostExe,$image,$false)
        if((Get-RelayDigest $image) -ne $Hash){throw 'Relay build changed.'}
        $account=New-ScheduledTaskPrincipal -UserId $identity.User.Value -LogonType S4U -RunLevel Highest
        $action=New-ScheduledTaskAction -Execute $image -Argument "receive $Key $Sender"
        $settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)
        $null=Register-ScheduledTask -TaskName $task -Principal $account -Action $action -Settings $settings
        $registered=$true
        Start-ScheduledTask -TaskName $task
        while(!$process.WaitForExit(1000)){
            if((Get-ScheduledTask -TaskName $task).State -eq 'Ready'){break}
        }
        for($i=0;$i -lt 40;$i++){
            if((Get-ScheduledTask -TaskName $task).State -eq 'Ready'){break}
            Start-Sleep -Milliseconds 100
        }
        $code=(Get-ScheduledTaskInfo -TaskName $task).LastTaskResult
    } finally {
        if($registered){
            if((Get-ScheduledTask -TaskName $task).State -eq 'Running'){Stop-ScheduledTask -TaskName $task}
            Unregister-ScheduledTask -TaskName $task -Confirm:$false
        }
        if($created){
            for($i=0;$i -lt 20 -and [IO.File]::Exists($image);$i++){
                try{[IO.File]::Delete($image)}catch{Start-Sleep -Milliseconds 100}
            }
            [IO.Directory]::Delete($work,$false)
        }
    }
    exit $code
}
if($Mixer){
    $Key=$Mixer
    $arguments="mixer $Key $OwnerPid"
} else {
    if($ChooseFile){
        Add-Type -AssemblyName System.Windows.Forms
        $dialog=New-Object System.Windows.Forms.OpenFileDialog
        $dialog.Title='AlongDesk Audio'
        $dialog.Filter='Audio|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.opus;*.ogg;*.wma|All files|*.*'
        try {
            if($dialog.ShowDialog() -ne [Windows.Forms.DialogResult]::OK){return}
            $Media=$dialog.FileName
        } finally {$dialog.Dispose()}
    }
    if(!$Media){throw 'Use -Media <file> or -ChooseFile.'}
    $mediaPath=(Get-Item -LiteralPath $Media -ErrorAction Stop).FullName
    if(![IO.File]::Exists($mediaPath)){throw 'A local media file is required.'}
    $binary=Get-Item -LiteralPath (Get-Command $FFplay -CommandType Application -ErrorAction Stop|Select-Object -First 1).Source
    $player=$binary.FullName
    if($binary.LinkType -eq 'SymbolicLink' -and $binary.Target){$player=@($binary.Target)[0]}
    if([IO.Path]::GetFileName($player) -ne 'ffplay.exe'){throw 'Expected ffplay.exe.'}
    $Key=[guid]::NewGuid().ToString('N')
    $arguments="play $Key ""$player"" ""$mediaPath"""
}
if(!$Log){$Log=Join-Path $env:TEMP "AlongDesk-Render-$Key.log"}
if((Test-Path -LiteralPath $Log) -or (Test-Path -LiteralPath "$Log.err")){throw 'Use a new log name.'}
$Hash=Get-RelayDigest $hostExe
$source=$null
$setup=$null
try {
    $source=Start-Process -FilePath $hostExe -WorkingDirectory $dir -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput $Log -RedirectStandardError "$Log.err"
    for($i=0;$i -lt 75;$i++){
        if($source.HasExited){throw "Relay sender failed. $Log.err"}
        if((Get-Content -LiteralPath $Log -First 1) -eq 'waiting for renderer'){break}
        Start-Sleep -Milliseconds 50
    }
    if($i -eq 75){throw 'Sender initialization timeout.'}
    $setup=Start-Process -FilePath $pwsh -ArgumentList "-NoProfile -NonInteractive -File ""$PSCommandPath"" -Key $Key -Sender $($source.Id) -Hash $Hash" -WindowStyle Hidden -PassThru
    Write-Output "Audio log $Log"
    while(!$source.WaitForExit(500)){
        if($setup.HasExited -and $setup.ExitCode){throw "Renderer task exited with $($setup.ExitCode)."}
    }
    $source.WaitForExit()
    if(!$setup.WaitForExit(15000) -or $setup.ExitCode -or $source.ExitCode){
        throw "Relay failed. Sender $($source.ExitCode), receiver $($setup.ExitCode). See $Log.err"
    }
    Get-Content -LiteralPath $Log -Tail 1
} finally {
    if($source -and !$source.HasExited){$source.Kill();$null=$source.WaitForExit(1500)}
    if($setup -and !$setup.HasExited){$null=$setup.WaitForExit(12000)}
}
