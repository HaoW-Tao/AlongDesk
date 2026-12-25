<#
.SYNOPSIS
    Deploys the AlongDesk Agent Skill (SKILL.md, agents/openai.yaml, and reference docs)
    to Codex, DeepSeek Harness, Claude Code, Antigravity, or a target workspace directory.
#>
[CmdletBinding()]
param(
    [ValidateSet('all', 'codex', 'dsh', 'claude', 'antigravity', 'workspace')]
    [string]$Target = 'all',

    [string]$WorkspacePath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Locate package/repo root whether invoked from scripts/install-skill.ps1 or skills/alongdesk/install-skill.ps1
$here = $PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $here 'SKILL.md')) {
    $skillSource = $here
    $repoRoot = [IO.Path]::GetFullPath((Join-Path $here '..\..'))
} else {
    $repoRoot = [IO.Path]::GetFullPath((Join-Path $here '..'))
    $skillSource = $repoRoot
}

$skillMdPath = Join-Path $skillSource 'SKILL.md'
if (-not (Test-Path -LiteralPath $skillMdPath)) {
    $skillMdPath = Join-Path $repoRoot 'SKILL.md'
}
if (-not (Test-Path -LiteralPath $skillMdPath)) {
    throw "Cannot locate SKILL.md from $here"
}

$docsSource = if (Test-Path -LiteralPath (Join-Path $skillSource 'docs\computer-agent.md')) {
    Join-Path $skillSource 'docs'
} else {
    Join-Path $repoRoot 'docs'
}

$openaiYamlSource = @(
    (Join-Path $skillSource 'agents\openai.yaml'),
    (Join-Path $repoRoot '.agents\skills\alongdesk\agents\openai.yaml')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

$destinations = [System.Collections.Generic.List[string]]::new()
switch ($Target) {
    'codex'       { $destinations.Add((Join-Path $HOME '.codex\skills\alongdesk')) }
    'dsh'         { $destinations.Add((Join-Path $HOME '.dsh\skills\alongdesk')) }
    'claude'      { $destinations.Add((Join-Path $HOME '.claude\skills\alongdesk')) }
    'antigravity' { $destinations.Add((Join-Path $HOME '.gemini\config\skills\alongdesk')) }
    'workspace'   {
        $ws = if ($WorkspacePath) { [IO.Path]::GetFullPath($WorkspacePath) } else { (Get-Location).Path }
        $destinations.Add((Join-Path $ws '.agents\skills\alongdesk'))
    }
    'all' {
        $destinations.Add((Join-Path $HOME '.codex\skills\alongdesk'))
        $destinations.Add((Join-Path $HOME '.dsh\skills\alongdesk'))
        $destinations.Add((Join-Path $HOME '.claude\skills\alongdesk'))
        $destinations.Add((Join-Path $HOME '.gemini\config\skills\alongdesk'))
    }
}

$skillContent = [IO.File]::ReadAllText($skillMdPath)
$repoUri = ([Uri]$repoRoot).AbsoluteUri.TrimEnd('/')

$repoWorkspaceSkillDir = [IO.Path]::GetFullPath((Join-Path $repoRoot '.agents\skills\alongdesk'))

foreach ($dest in $destinations) {
    $destFull = [IO.Path]::GetFullPath($dest)
    New-Item -ItemType Directory -Path $destFull -Force | Out-Null

    if ([string]::Equals($destFull, $repoWorkspaceSkillDir, [StringComparison]::OrdinalIgnoreCase)) {
        $workspaceSkillMd = $skillContent -replace '\]\(docs/', '](../../../docs/'
        [IO.File]::WriteAllText((Join-Path $destFull 'SKILL.md'), $workspaceSkillMd)
        Write-Output "Synced in-repo workspace skill -> $destFull"
        continue
    }

    $destSkillMd = $skillContent -replace '\.\\scripts\\install-skill\.ps1', './install-skill.ps1'
    [IO.File]::WriteAllText((Join-Path $destFull 'SKILL.md'), $destSkillMd)

    if ($openaiYamlSource) {
        $agentsDir = New-Item -ItemType Directory -Path (Join-Path $destFull 'agents') -Force
        $targetYaml = [IO.Path]::GetFullPath((Join-Path $agentsDir.FullName 'openai.yaml'))
        if (-not [string]::Equals([IO.Path]::GetFullPath($openaiYamlSource), $targetYaml, [StringComparison]::OrdinalIgnoreCase)) {
            Copy-Item -LiteralPath $openaiYamlSource -Destination $targetYaml -Force
        }
    }

    $targetInstaller = [IO.Path]::GetFullPath((Join-Path $destFull 'install-skill.ps1'))
    if (-not [string]::Equals([IO.Path]::GetFullPath($PSCommandPath), $targetInstaller, [StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $PSCommandPath -Destination $targetInstaller -Force
    }

    if (Test-Path -LiteralPath $docsSource) {
        $destDocs = New-Item -ItemType Directory -Path (Join-Path $destFull 'docs') -Force
        foreach ($doc in Get-ChildItem -LiteralPath $docsSource -Filter '*.md' -File) {
            $docText = [IO.File]::ReadAllText($doc.FullName)
            # Keep ../SKILL.md local to the skill folder; point package-root files (README/SECURITY/HeadlessSession) to the installation directory.
            $docText = $docText -replace '\]\((?:\.\./)+SKILL\.md', '](../SKILL.md'
            $docText = $docText -replace '\]\((?:\.\./)+(?!SKILL\.md)', "]($repoUri/"
            [IO.File]::WriteAllText((Join-Path $destDocs.FullName $doc.Name), $docText)
        }
    }
    Write-Output "Installed AlongDesk skill -> $destFull"
}
