param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
$version = ([xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
Push-Location $repoRoot
try {
    if ((dotnet --version).Trim() -notmatch '^10\.0\.\d+$') { throw 'A stable .NET SDK 10.0.x is required.' }
    New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
    $zipPath = Join-Path $outputRoot "AlongDesk-$version-win-x64.zip"
    if (Test-Path -LiteralPath $zipPath) { throw 'Package already exists; choose a fresh OutputDirectory.' }
    & .\native\build.cmd
    if ($LASTEXITCODE -ne 0) { throw 'RDP preview build failed.' }
    & .\HeadlessSession\build.cmd --native-only
    if ($LASTEXITCODE -ne 0) { throw 'Full session native build failed.' }
    $stage = Join-Path $outputRoot ('stage-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    & "$PSScriptRoot/package-diagnostics.ps1" -OutputDirectory $stage -CmdOnly
    # All bundled apphosts load one private desktop runtime from the extracted ZIP.
    $metadata = dotnet msbuild src/Host/AlongDesk.Host.csproj -nologo -getProperty:NetCoreRoot,BundledNETCoreAppPackageVersion
    if ($LASTEXITCODE -ne 0) { throw 'Cannot locate the SDK runtime.' }
    $properties = ($metadata -join "`n" | ConvertFrom-Json).Properties
    $runtimeVersion = $properties.BundledNETCoreAppPackageVersion
    $runtime = New-Item -ItemType Directory -Path (Join-Path $stage 'runtime')
    foreach ($component in @('host/fxr', 'shared/Microsoft.NETCore.App', 'shared/Microsoft.WindowsDesktop.App')) {
        $target = New-Item -ItemType Directory -Force -Path (Join-Path $runtime.FullName $component)
        Copy-Item -LiteralPath (Join-Path $properties.NetCoreRoot "$component/$runtimeVersion") -Destination $target.FullName -Recurse
    }
    foreach ($notice in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
        Copy-Item -LiteralPath (Join-Path $properties.NetCoreRoot $notice) -Destination $runtime.FullName
    }
    foreach ($project in @('src/Host/AlongDesk.Host.csproj', 'src/Cli/AlongDesk.Cli.csproj', 'src/Worker/AlongDesk.Worker.csproj', 'src/Mcp/AlongDesk.Mcp.csproj')) {
        dotnet publish $project -c Release --nologo -o $stage -p:ContinuousIntegrationBuild=true -p:AppHostRelativeDotNet=runtime
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $project" }
    }
    dotnet publish src/Client/AlongDesk.Client.csproj -c Release --nologo -o (Join-Path $stage 'sdk') -p:ContinuousIntegrationBuild=true
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed: AlongDesk.Client' }
    if (!(Test-Path -LiteralPath (Join-Path $stage 'AlongDesk.Preview.dll'))) { throw 'Missing shared preview library.' }

    # Full uses the root Host and Worker apphosts. Only the native payload is staged.
    $full = Join-Path $stage 'HeadlessSession'
    $out = (New-Item -ItemType Directory -Path (Join-Path $full 'out') -Force).FullName
    foreach ($name in @('FullBroker.exe','FullHost.dll')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "HeadlessSession/out/$name") -Destination $out
    }
    $player = New-Item -ItemType Directory -Path (Join-Path $full 'Audio')
    $relay = New-Item -ItemType Directory -Path (Join-Path $out 'Audio')
    foreach ($name in 'Play.ps1','InstallDesktopAudio.ps1') {
        Copy-Item -LiteralPath (Join-Path $repoRoot "HeadlessSession/Audio/$name") -Destination $player.FullName
    }
    foreach ($name in 'AudioRelay.exe','AlongDeskTap.dll','WinPcmFork.dll','WinPcmForkSetup.exe','WinPcmForkEffect.dll') {
        Copy-Item -LiteralPath (Join-Path $repoRoot "HeadlessSession/out/Audio/$name") -Destination $relay.FullName
    }
    foreach ($name in @('Open.ps1','Open Desktop.cmd','Connect Directly.cmd','View Only Test.cmd',
        'Play Audio.cmd','README.md','README.zh-CN.md','SKILL.md','COPYRIGHT','LICENSE','THIRD_PARTY.md','THIRD_PARTY.zh-CN.md',
        'docs','licenses')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "HeadlessSession/$name") -Destination $full -Recurse
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party/WinPcmFork/LICENSE') -Destination (Join-Path $full 'licenses/WinPcmFork-MIT.txt')
    foreach ($example in @('DemoApp', 'QuickStart')) {
        $project = Join-Path $repoRoot "examples/$example/AlongDesk.$example.csproj"
        $target = Join-Path $stage "examples/$example"
        dotnet publish $project -c Release --nologo -o $target -p:ContinuousIntegrationBuild=true -p:AppHostRelativeDotNet=../../runtime
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $example" }
        Get-ChildItem -LiteralPath (Join-Path $repoRoot "examples/$example") -File |
            Where-Object { $_.Extension -in @('.cs', '.csproj') } |
            Copy-Item -Destination $target
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'examples/alongdesk_client.py') -Destination (Join-Path $stage 'examples')
    foreach ($name in @('README.md', 'README.zh-CN.md', 'SKILL.md', 'LICENSE', 'COPYRIGHT', 'THIRD_PARTY.md', 'THIRD_PARTY.zh-CN.md', 'SECURITY.md', 'SECURITY.zh-CN.md')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot $name) -Destination $stage
    }
    # Include portable documentation.
    $stageDocs = New-Item -ItemType Directory -Path (Join-Path $stage 'docs') -Force
    foreach ($name in @(
        'usage.md', 'usage.zh-CN.md',
        'session-routes.md', 'session-routes.zh-CN.md',
        'rdp-child-session.md', 'rdp-child-session.zh-CN.md',
        'rdp-evidence.md', 'rdp-evidence.zh-CN.md',
        'interfaces.md', 'interfaces.zh-CN.md',
        'executor-interface.md', 'executor-interface.zh-CN.md',
        'client-quickstart.md', 'client-quickstart.zh-CN.md',
        'input.md', 'input.zh-CN.md',
        'mcp-computer-use.md', 'mcp-computer-use.zh-CN.md',
        'computer-agent.md', 'computer-agent.zh-CN.md',
        'interface-naming.md', 'interface-naming.zh-CN.md',
        'diagnostics.md', 'diagnostics.zh-CN.md',
        'release.md', 'release.zh-CN.md',
        'scenarios.md', 'scenarios.zh-CN.md'
    )) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "docs/$name") -Destination $stageDocs.FullName
    }
    $skill = New-Item -ItemType Directory -Path (Join-Path $stage 'skills/alongdesk') -Force
    Copy-Item -LiteralPath (Join-Path $stage 'SKILL.md') -Destination $skill.FullName
    Copy-Item -LiteralPath (Join-Path $repoRoot 'scripts/install-skill.ps1') -Destination $skill.FullName
    $skillAgents = New-Item -ItemType Directory -Path (Join-Path $skill.FullName 'agents') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot '.agents/skills/alongdesk/agents/openai.yaml') -Destination $skillAgents.FullName
    $skillDocs = New-Item -ItemType Directory -Path (Join-Path $skill.FullName 'docs')
    foreach ($doc in Get-ChildItem -LiteralPath $stageDocs.FullName -File) {
        # The skill mirrors the references, while the guides outside docs/ stay at the package root.
        $content = [IO.File]::ReadAllText($doc.FullName) -replace '\]\(\.\./(?!SKILL\.md)', '](../../../'
        [IO.File]::WriteAllText((Join-Path $skillDocs.FullName $doc.Name), $content)
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'licenses') -Destination $stage -Recurse
    # Compress the desktop runtime for distribution.
    Add-Type -AssemblyName System.IO.Compression
    $stream = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew)
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            [string[]]$names = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object {
                [IO.Path]::GetRelativePath($stage, $_.FullName).Replace('\','/')
            })
            if ($names -match '(^|/)(Desk2K\.|DeskView\.)') { throw 'Retired viewer in package.' }
            [Array]::Sort($names, [StringComparer]::Ordinal)
            foreach ($name in $names) {
                $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
                $entry.ExternalAttributes = 0
                $source = [IO.File]::OpenRead((Join-Path $stage $name))
                $destination = $entry.Open()
                try { $source.CopyTo($destination) } finally { $destination.Dispose(); $source.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
    Write-Output "Package: $zipPath"
    Write-Output "Staging retained: $stage"
} finally { Pop-Location }
