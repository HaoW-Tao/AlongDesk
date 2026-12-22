# PowerShell 5.1 / 7 x64. Only a fixed release file list is staged for the broker.
param(
    [ValidateSet('Auto','DXGI','WGC')][string]$Capture='Auto',
    [ValidateSet(120,144,240,333)][int]$Hz=144,
    [switch]$ViewOnly,
    [switch]$AutoConnect,
    [switch]$TestMode,
    [switch]$SkipAudioCheck,
    [switch]$KeepFullAudio,
    [switch]$NativeMainAudio,
    [switch]$Elevated
)
$ErrorActionPreference='Stop'
try {
    $files=@('HeadlessSession.exe','HeadlessSession.dll','HeadlessSession.deps.json',
             'HeadlessSession.runtimeconfig.json','FullBroker.exe','FullHost.dll','Desk2K.dll','ConsoleAudio.exe')
    $out=Join-Path $PSScriptRoot 'out'
    foreach($item in $files){
        if(![IO.File]::Exists((Join-Path $out $item))){throw "缺少 out\$item。请先在本目录完成 build.cmd 构建。"}
    }
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $admin=([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if(!$admin -or ![Environment]::Is64BitProcess){
        if($Elevated){throw '需要 64 位 PowerShell 和管理员权限。'}
        $sys=if([Environment]::Is64BitProcess){'System32'}else{'Sysnative'}
        $options="-NoProfile -NonInteractive -File ""$PSCommandPath"" -Elevated -Capture $Capture -Hz $Hz"
        if($ViewOnly){$options+=' -ViewOnly'}
        if($AutoConnect){$options+=' -AutoConnect'}
        if($TestMode){$options+=' -TestMode'}
        if($SkipAudioCheck){$options+=' -SkipAudioCheck'}
        if($KeepFullAudio){$options+=' -KeepFullAudio'}
        if($NativeMainAudio){$options+=' -NativeMainAudio'}
        $engine=if ([Environment]::Is64BitProcess) {(Get-Process -Id $PID).Path} else {"$env:windir\$sys\WindowsPowerShell\v1.0\powershell.exe"}
        $proc=Start-Process $engine -ArgumentList $options -Verb RunAs -WindowStyle Hidden -WorkingDirectory $PSScriptRoot -PassThru -Wait
        exit $proc.ExitCode
    }
    function New-RunFolder([string]$Path) {
        if ($PSVersionTable.PSEdition -eq 'Desktop') { return [IO.Directory]::CreateDirectory($Path,$security) }
        $dir=[IO.DirectoryInfo]::new($Path)
        [IO.FileSystemAclExtensions]::Create($dir,$security)
        return $dir
    }
    $runs=Join-Path $PSScriptRoot 'Runs'
    $security=[Security.AccessControl.DirectorySecurity]::new()
    # Persist only opt-in DPAPI ciphertext outside any disposable run or build output.
    $security.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
    $privateDir=New-RunFolder (Join-Path $PSScriptRoot 'Private')
    if($privateDir.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Private 不能是重解析点。'}
    $user=$identity.User.Value
    $acl="O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;$user)"
    $security.SetSecurityDescriptorSddlForm($acl)
    $parent=New-RunFolder $runs
    if($parent.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Runs 不能是重解析点。'}
    $work=Join-Path $runs ('Full-'+[Guid]::NewGuid().ToString('N'))
    $folder=New-RunFolder $work
    if($folder.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '运行目录不能是重解析点。'}
    # The normal-integrity seat may write diagnostic data, never launch files or route metadata.
    $security.SetSecurityDescriptorSddlForm($acl.Replace('0x1200a9','0x1301bf'))
    $null=New-RunFolder (Join-Path $work 'logs')
    $staged=@()
    try {
        $files+='Audio\SessionAudio.dll'
        if(!$NativeMainAudio){
            $files+=@('Audio\SessionEffect.dll','Audio\SessionSetup.exe')
        }
        foreach($item in $files){
            $source=Join-Path $out $item
            $target=Join-Path $work ([IO.Path]::GetFileName($item))
            $hash=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
            [IO.File]::WriteAllBytes($target,[IO.File]::ReadAllBytes($source))
            $staged+=$target
            if((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash){throw "复制校验失败 $item"}
        }
        if($KeepFullAudio){[IO.File]::WriteAllText((Join-Path $work 'keep-full-audio'),'1')}
        if(!$NativeMainAudio){[IO.File]::WriteAllText((Join-Path $work 'desktop-audio'),'1')}
        $options="--connect $Capture $Hz"
        if($ViewOnly){$options+=' --view-only'}
        if($AutoConnect){$options+=' --auto-connect'}
        if($TestMode){$options+=' --test-mode'}
        if($SkipAudioCheck){$options+=' --skip-audio-check'}
        $client=Start-Process -FilePath (Join-Path $work 'HeadlessSession.exe') -ArgumentList $options -WorkingDirectory $work -PassThru -Wait -WindowStyle Normal
        $result=$client.ExitCode
        if($result -and !(Test-Path -LiteralPath (Join-Path $work 'reported'))){
            throw "启动异常，退出码 $result。请检查发行包的 runtime 目录和 $work。Full 不可用时可改用 AlongDesk 的 RDP 子会话。"
        }
    } finally {
        foreach($file in $staged){
            for($i=0;$i -lt 20;$i++){
                try{[IO.File]::Delete($file);break}catch{Start-Sleep -Milliseconds 150}
            }
            if([IO.File]::Exists($file)){Write-Warning "仍被占用 $file"}
        }
    }
    exit $result
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message,'AlongDesk · Full',0,16)
    exit 1
}
