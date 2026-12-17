param(
    [ValidateSet('Coordinator', 'Worker')]
    [string] $Role = 'Coordinator',
    [uint32] $HostSession = 0,
    [string] $HostInstance = '',
    [string] $Channel = '',
    [string] $OutputDirectory = ''
)

# Self-contained example: only creates example files and starts a worker when explicitly run.
# Build AlongDesk.sln in Release first; use an elevated PowerShell under the same account as the host.
$ErrorActionPreference = 'Stop'
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$alongdeskCtl = Join-Path $PSScriptRoot '..\src\Cli\bin\Release\net10.0-windows\alongdeskctl.exe'
if ($HostSession -eq 0) { $HostSession = [Diagnostics.Process]::GetCurrentProcess().SessionId }

function Invoke-AlongDesk([string] $Method, [hashtable] $Parameters = @{}) {
    $requestJson = ConvertTo-Json -InputObject $Parameters -Depth 12 -Compress
    $raw = $requestJson | & $alongdeskCtl --host-session $HostSession $Method --stdin
    $response = ($raw -join "`n") | ConvertFrom-Json
    if (!$response.ok) { throw "$($response.error.code): $($response.error.message)" }
    return $response.result
}

function Send-AlongDeskMessage([string] $Destination, [hashtable] $Payload) {
    Invoke-AlongDesk 'message.send' @{ to = $Destination; channel = $Channel; payload = $Payload } | Out-Null
}

function Assert-HostInstance {
    $current = Invoke-AlongDesk 'session.status'
    if ($current.instanceId -ne $HostInstance) { throw 'The host was restarted; this example run has stopped.' }
}

if ($Role -eq 'Worker') {
    if (!$Channel -or !$HostInstance) { throw 'Worker requires Channel and HostInstance.' }
    $workerSession = [Diagnostics.Process]::GetCurrentProcess().SessionId
    if ($workerSession -eq $HostSession) { throw 'Worker must run in the child session.' }
    $deadline = [DateTime]::UtcNow.AddMinutes(2)
    while ([DateTime]::UtcNow -lt $deadline) {
        Assert-HostInstance
        $inbox = Invoke-AlongDesk 'message.receive' @{ channel = $Channel }
        foreach ($message in @($inbox.messages)) {
            $job = $message.payload
            if ($job.kind -eq 'cancel') {
                Invoke-AlongDesk 'message.ack' @{ channel = $Channel; ids = @($message.id) } | Out-Null
                Send-AlongDeskMessage 'main' @{ kind = 'cancelled'; sessionId = $workerSession }
                return
            }
            if ($job.kind -ne 'summarize') { continue }
            try {
                Send-AlongDeskMessage 'main' @{ kind = 'progress'; jobId = $job.jobId; stage = 'reading'; sessionId = $workerSession }
                $rows = @(Import-Csv -LiteralPath $job.inputPath)
                $sum = ($rows | Measure-Object -Property value -Sum).Sum
                $result = @{ jobId = $job.jobId; rows = $rows.Count; sum = $sum; workerSessionId = $workerSession }
                $result | ConvertTo-Json | Set-Content -LiteralPath $job.outputPath -Encoding UTF8
                Send-AlongDeskMessage 'main' @{ kind = 'completed'; jobId = $job.jobId; outputPath = $job.outputPath; sessionId = $workerSession }
            }
            catch {
                Send-AlongDeskMessage 'main' @{ kind = 'failed'; jobId = $job.jobId; message = $_.Exception.Message }
            }
            Invoke-AlongDesk 'message.ack' @{ channel = $Channel; ids = @($message.id) } | Out-Null
            return
        }
        Start-Sleep -Milliseconds 300
    }
    throw 'No job arrived within two minutes.'
}

$status = Invoke-AlongDesk 'session.status'
if (!$status.ready) { throw 'Connect the host and wait until session.status reports ready:true.' }
if ($HostSession -ne [Diagnostics.Process]::GetCurrentProcess().SessionId) {
    throw 'Run the coordinator in the host parent session.'
}
$HostInstance = $status.instanceId
$Channel = 'example-' + [Guid]::NewGuid().ToString('N')
if (!$OutputDirectory) { $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ('alongdesk-' + $Channel) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new output directory for this example run.' }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$inputPath = Join-Path $OutputDirectory 'input.csv'
$childOutput = Join-Path $OutputDirectory 'child-summary.json'
1..1000 | ForEach-Object { [pscustomobject]@{ value = $_; category = $_ % 5 } } |
    Export-Csv -LiteralPath $inputPath -NoTypeInformation -Encoding UTF8
$powerShellExe = Join-Path $PSHOME 'powershell.exe'
if (!(Test-Path -LiteralPath $powerShellExe)) { $powerShellExe = Join-Path $PSHOME 'pwsh.exe' }
$workerArguments = '-NoProfile -WindowStyle Hidden -File "{0}" -Role Worker -HostSession {1} -HostInstance {2} -Channel {3}' -f `
    $PSCommandPath, $HostSession, $HostInstance, $Channel
Invoke-AlongDesk 'process.launch' @{
    sessionId = [uint32]$status.childSessionId
    executable = $powerShellExe
    arguments = $workerArguments
    workingDirectory = $PSScriptRoot
} | Out-Null

$jobId = [Guid]::NewGuid().ToString('N')
Send-AlongDeskMessage 'child' @{ kind = 'summarize'; jobId = $jobId; inputPath = $inputPath; outputPath = $childOutput }
$finished = $false
try {
    # This work runs in the main session while the child worker reads and sums the data.
    Import-Csv -LiteralPath $inputPath | Group-Object -Property category |
        Select-Object Name, Count | Export-Csv -LiteralPath (Join-Path $OutputDirectory 'main-groups.csv') -NoTypeInformation -Encoding UTF8
    $deadline = [DateTime]::UtcNow.AddMinutes(2)
    while ([DateTime]::UtcNow -lt $deadline) {
        Assert-HostInstance
        $inbox = Invoke-AlongDesk 'message.receive' @{ channel = $Channel }
        foreach ($message in @($inbox.messages)) {
            $result = $message.payload
            Invoke-AlongDesk 'message.ack' @{ channel = $Channel; ids = @($message.id) } | Out-Null
            if ($result.jobId -ne $jobId) { continue }
            if ($result.kind -eq 'failed') { $finished = $true; throw $result.message }
            if ($result.kind -eq 'completed') {
                $finished = $true
                Write-Output "Parent session: $HostSession; child session: $($result.sessionId)"
                Write-Output "Outputs: $OutputDirectory"
                Get-Content -LiteralPath $result.outputPath
                return
            }
        }
        Start-Sleep -Milliseconds 300
    }
    throw 'Worker result did not arrive within two minutes.'
}
finally {
    if (!$finished) {
        try { Send-AlongDeskMessage 'child' @{ kind = 'cancel'; jobId = $jobId } } catch { }
    }
}
