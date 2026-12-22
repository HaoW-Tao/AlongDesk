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
$dir = Join-Path $env:ProgramFiles 'WindowsSessionAudio'
$dll = Join-Path $dir 'SessionEffect.dll'
$state = Join-Path $dir 'endpoint.json'
$page = Join-Path $dir 'Control.bin'
$setup = Join-Path $BuildDirectory 'SessionSetup.exe'
$binary = Join-Path $BuildDirectory 'SessionEffect.dll'
$cls = '{E6A1D862-78F3-41C4-90DC-8653EEE980D3}'
$com = "SOFTWARE\Classes\CLSID\$cls"
$hive = [Microsoft.Win32.Registry]::LocalMachine
$single = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5'
$chain = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13'
$disabled = '{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5'
$owner = $hive.OpenSubKey("$com\InprocServer32")
if ($owner) {
    try { if ($owner.GetValue('') -ne $dll) { throw 'A different installation owns the COM class.' } }
    finally { $owner.Dispose() }
}
if (Test-Path -LiteralPath $dir) {
    if ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected installation path.' }
}
$previous = if (Test-Path -LiteralPath $state) { Get-Content -Raw -LiteralPath $state | ConvertFrom-Json }
if ($Uninstall) {
    if (!$previous) { if ($owner) { throw 'Missing installation record.' }; return }
    $id = $previous.id
    $setup = Join-Path $dir 'SessionSetup.exe'
} else {
    $device = & $setup device
    if ($LASTEXITCODE -or $device -notmatch '(\{[0-9a-f-]{36}\})$') { throw 'No default device.' }
    $id = $Matches[1]
    if ($StageDevice) { [IO.File]::WriteAllText("$PSScriptRoot\desktop-audio",$device) }
    if ($previous -and $previous.id -ne $id) { throw 'Uninstall from the previous endpoint before moving the effect.' }
    $bytes = [long](& $setup size $Capacity)
    if ($LASTEXITCODE -or $bytes -le 0) { throw 'Invalid control page size.' }
    $hash = (Get-FileHash -LiteralPath $binary).Hash
}
if ($id -notmatch '^\{[0-9a-f-]{36}\}$') { throw 'Invalid endpoint.' }
$path = "SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\$id\FxProperties"
$fx = $hive.OpenSubKey($path,[Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,
    ([Security.AccessControl.RegistryRights]::QueryValues -bor [Security.AccessControl.RegistryRights]::SetValue))
if (!$fx) { throw "No writable stream effect configuration for $id." }

function Invoke-AudioChange([scriptblock]$Change) {
    $deps = @((Get-Service Audiosrv).DependentServices | Where-Object Status -eq Running | ForEach-Object Name)
    try {
        foreach ($service in $deps) { Stop-Service -Name $service }
        Stop-Service -Name Audiosrv
        & $Change
    } finally {
        Start-Service -Name Audiosrv
        foreach ($service in $deps) { Start-Service -Name $service }
    }
    Start-Sleep -Milliseconds 1000
}
function Remove-SessionEffect($original) {
    $all = @($fx.GetValue($chain) | Where-Object { $_ })
    $others = @($all | Where-Object { $_ -ne $cls })
    if ($all -contains $cls) {
        if ($original.single -and $others.Count -eq 1 -and $others[0] -eq $original.single) {
            $fx.SetValue($single,$original.single,'String')
            $fx.DeleteValue($chain,$false)
        } elseif ($others.Count) { $fx.SetValue($chain,[string[]]$others,'MultiString') }
        else { $fx.DeleteValue($chain,$false) }
    }
    if (Test-Path "HKLM:\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$cls") {
        & $setup unregister
        if ($LASTEXITCODE) { throw 'APO removal failed.' }
    }
    $hive.DeleteSubKey("$com\InprocServer32",$false)
    $hive.DeleteSubKey($com,$false)
    foreach ($file in $dll,$page,"$dir\SessionSetup.exe",$state) { [IO.File]::Delete($file) }
    if ([IO.Directory]::Exists($dir) -and ![IO.Directory]::GetFileSystemEntries($dir).Length) {
        [IO.Directory]::Delete($dir,$false)
    }
}

try {
    if ($Uninstall) { Invoke-AudioChange { Remove-SessionEffect $previous }; return }
    if ($fx.GetValue($disabled) -eq 1) { throw 'Audio enhancements are disabled.' }
    $list = @($fx.GetValue($chain) | Where-Object { $_ })
    if ($previous) {
        if (!$owner -or $list -notcontains $cls) { throw 'Unexpected effect registration.' }
        if ((Get-FileHash -LiteralPath $dll).Hash -eq $hash -and (Get-Item -LiteralPath $page).Length -eq $bytes) { return }
        if (!$previous.alongDesk) { throw 'Uninstall the standalone effect before changing its version.' }
        Invoke-AudioChange {
            Copy-Item -LiteralPath $binary,$setup -Destination $dir -Force
            $stream = [IO.File]::Create($page)
            try { $stream.SetLength($bytes) } finally { $stream.Dispose() }
        }
        return
    }
    if ($owner -or $list -contains $cls -or (Test-Path -LiteralPath $dir)) { throw 'Conflicting installation.' }
    $original = @{ id=$id; single=$fx.GetValue($single); alongDesk=$true }
    # Replace the pre-release AlongDesk effect in the same service interruption.
    $legacy = '{E01A69B2-26A2-4C4D-A64D-6BB195688AAD}'
    $oldDir = "$env:ProgramFiles\AlongDeskAudio"
    $oldCom = "SOFTWARE\Classes\CLSID\$legacy"
    $migrate = $list -contains $legacy
    if ($migrate) {
        if ([Microsoft.Win32.Registry]::GetValue("HKEY_LOCAL_MACHINE\$oldCom\InprocServer32",'','') -ne "$oldDir\AlongDeskSfx.dll" -or
            (Get-Item -LiteralPath $oldDir).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            @(Get-ChildItem -LiteralPath $oldDir -Filter '*.json').Count -ne 1) { throw 'Check the previous AlongDesk installation.' }
        $original.single = (Get-Content -Raw -LiteralPath "$oldDir\$id.json" | ConvertFrom-Json).single
        $list = @($list | Where-Object { $_ -ne $legacy })
    }
    if (!$list -and $original.single) { $list = @($original.single) }
    [void][IO.Directory]::CreateDirectory($dir)
    try {
        [IO.File]::WriteAllText($state,($original | ConvertTo-Json -Compress))
        Copy-Item -LiteralPath $binary,$setup -Destination $dir
        $stream = [IO.File]::Create($page)
        try { $stream.SetLength($bytes) } finally { $stream.Dispose() }
        Invoke-AudioChange {
            $key = $hive.CreateSubKey("$com\InprocServer32")
            try { $key.SetValue('',$dll); $key.SetValue('ThreadingModel','Both') } finally { $key.Dispose() }
            & $setup register
            if ($LASTEXITCODE) { throw 'APO registration failed.' }
            $fx.SetValue($chain,[string[]](@($cls)+$list),'MultiString')
            $fx.DeleteValue($single,$false)
            if ($migrate) {
                & $setup unregister-legacy
                if ($LASTEXITCODE) { throw 'Legacy APO removal failed.' }
                $hive.DeleteSubKey("$oldCom\InprocServer32",$false)
                $hive.DeleteSubKey($oldCom,$false)
                foreach ($name in 'AlongDeskSfx.dll','Control.bin',"$id.json") { [IO.File]::Delete("$oldDir\$name") }
                if (![IO.Directory]::GetFileSystemEntries($oldDir).Length) { [IO.Directory]::Delete($oldDir,$false) }
            }
        }
        if ($fx.GetValue($disabled) -eq 1) { throw 'Windows disabled the effect chain.' }
    } catch {
        Invoke-AudioChange {
            Remove-SessionEffect $original
            if ($fx.GetValue($disabled) -eq 1) { $fx.DeleteValue($disabled,$false) }
        }
        throw
    }
} finally { $fx.Dispose() }
