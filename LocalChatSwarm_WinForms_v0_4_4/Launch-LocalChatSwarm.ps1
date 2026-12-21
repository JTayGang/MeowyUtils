$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot 'LocalChatSwarm.ps1'

$tokens = $null
$parseErrors = $null
[System.Management.Automation.Language.Parser]::ParseFile(
    $scriptPath,
    [ref]$tokens,
    [ref]$parseErrors
) | Out-Null

if ($parseErrors.Count -gt 0) {
    Write-Host 'LocalChat Swarm could not start because the main script has PowerShell syntax errors:' -ForegroundColor Red
    foreach ($parseError in $parseErrors) {
        $line = $parseError.Extent.StartLineNumber
        $column = $parseError.Extent.StartColumnNumber
        Write-Host ("  Line {0}, column {1}: {2}" -f $line, $column, $parseError.Message) -ForegroundColor Yellow
    }
    exit 1
}

& $scriptPath
exit $LASTEXITCODE
