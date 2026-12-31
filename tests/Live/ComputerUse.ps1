#Requires -RunAsAdministrator
# Opt-in integration check. A prepared, idle Host must already be connected to an interactive child.
param([Parameter(Mandatory)][string]$Package, [switch]$Run)
$ErrorActionPreference = 'Stop'
if (-not $Run) { throw 'Use -Run on an idle test desktop. This launches two demo windows and sends child input.' }
$cli = (Resolve-Path -LiteralPath (Join-Path $Package 'alongdeskctl.exe')).Path
$demo = (Resolve-Path -LiteralPath (Join-Path $Package 'examples/DemoApp/AlongDesk.DemoApp.exe')).Path
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$runId = [guid]::NewGuid().ToString('N')
function Invoke-ComputerExample([string]$Method, [hashtable]$Body) {
    $reply = ($Body | ConvertTo-Json -Depth 16 -Compress) | & $cli "computer.$Method" --stdin | ConvertFrom-Json -Depth 64
    if ($LASTEXITCODE -ne 0 -or !$reply.ok) { throw "$Method failed. $($reply.error | ConvertTo-Json -Compress)" }
    return $reply.result
}
function Invoke-DemoAction([string]$Name, [hashtable]$Arguments, [hashtable]$After, [string]$View = '') {
    $operation = [guid]::NewGuid().ToString('N')
    $body = @{ computerId=$computerId; operationId=$operation; method=$Name; params=$Arguments; after=$After }
    if ($View) { $body.observationId = $View }
    $result = Invoke-ComputerExample act $body
    $receipt = (Invoke-ComputerExample status @{ computerId=$computerId; operationId=$operation }).receipt
    if ($result.error -or $result.dispatch -ne 'dispatched' -or $result.after.status -ne 'ok' -or
        $receipt.dispatch -ne $result.dispatch -or $receipt.state -ne 'finished') {
        throw "$Name failed. Inspect operation $operation. $($result | ConvertTo-Json -Depth 5 -Compress)"
    }
    return $result
}
function Select-DemoWindow([string]$Caption, [string]$Arguments, [hashtable]$View) {
    $launch = Invoke-DemoAction 'process.launch' @{ executable=$demo; arguments=$Arguments; elevated=$true; allowExistingInstance=$true } @{
        scope='windows'; titleContains=$Caption
        wait=@{ method='window.wait'; params=@{titleContains=$Caption;timeoutSeconds=10} }
    }
    $matches = @($launch.after.windows | Where-Object { $_.processId -eq $launch.result.processId -and $_.title -eq $Caption })
    if ($matches.Count -ne 1 -or $launch.after.truncated) { throw "No unique window for the launched PID and caption $Caption" }
    return (Invoke-DemoAction 'window.select' @{windowId=$matches[0].windowId} $View).after
}

$state = Invoke-ComputerExample status @{}
if (!$state.ready -or $state.occupied -or $state.takeoverActive) { throw 'Expected a ready, idle child desktop.' }
$computerId = $null
try {
    $state = Invoke-ComputerExample open @{openRequestId=$runId;allowedExecutables=@($demo)}
    $computerId = $state.computerId
    $deadline = [datetime]::UtcNow.AddSeconds(100)
    while ($state.state -eq 'opening' -and [datetime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 300
        $state = Invoke-ComputerExample status @{openRequestId=$runId}
    }
    if ($state.state -ne 'ready') { throw "Cannot open task $runId. $($state.error.message)" }
    $selector = @{automationId='EnableOutput'}
    $tree = Select-DemoWindow 'AlongDesk · UIA example' '' @{mode='tree';selector=$selector}
    $control = $tree.tree.elements[0]
    if ($control.toggleState -ne 'off') { throw 'Expected a new demo instance.' }
    $toggle = Invoke-DemoAction 'element.toggle' @{elementId=$control.elementId} @{
        mode='tree';selector=$selector;check=@{toggleState='on'};requireChange=$true
    } $tree.observationId
    if ($toggle.verification -ne 'matched') { throw 'UIA toggle change not confirmed.' }
    $caption = "AlongDesk target $runId"
    $pixels = @{mode='image';clientOnly=$true;maxWidth=320}
    $frame = Select-DemoWindow $caption "--target $runId" $pixels
    if ((Get-FileHash -LiteralPath $frame.image.path).Hash -ne $frame.image.sha256) { throw 'Image hash mismatch.' }
    # The bundled VisualDemoForm paints its button at the center of its client rectangle.
    $click = Invoke-DemoAction 'input.click' @{x=0.5;y=0.5;coordinateSpace='image_fraction'} $pixels $frame.observationId
    $press = Invoke-DemoAction 'input.press' @{key='A'} @{
        scope='windows';titleContains="$caption verified";check=@{titleContains="$caption verified"}
        wait=@{method='window.wait';params=@{titleContains="$caption verified";timeoutSeconds=5}}
    } $click.after.observationId
    if ($press.verification -ne 'matched') { throw 'Visual demo feedback missing.' }
    Write-Output 'PASS managed CLI with separate processes, UIA, scaled PNG, click, key and receipts.'
}
finally {
    if ($computerId) {
        $closed = Invoke-ComputerExample close @{computerId=$computerId}
        if (!$closed.stopped -or !$closed.inputReleased) { throw "Check cleanup for task $computerId." }
        Write-Output 'Worker stopped. Demo windows retained in the child session.'
    }
}
