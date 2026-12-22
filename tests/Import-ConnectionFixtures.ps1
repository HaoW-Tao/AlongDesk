# Import definitions only. Do not execute the diagnostic entry point.
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/AlongDesk-Diagnostics.ps1'))
foreach ($fn in [scriptblock]::Create($source).Ast.EndBlock.Statements) {
    if ($fn -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $fn.Name -in 'Select-DeskMode','Find-DeskAttempt','Read-DeskEvents','Invoke-DeskPolicyTrial',
            'Get-AlongDeskConnectionPlan','Get-DeskSharing','Get-DeskSmbActivity','Get-DeskSmbBlockReason',
            'New-DeskPreview','Get-DeskChangeReceipt','Read-DeskPolicyValues','Undo-DeskBackup','Test-ClassicApplied') {
        . ([scriptblock]::Create($fn.Extent.Text))
    }
}
