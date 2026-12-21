$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot 'LocalChatSwarm.ps1'
$tokens = $null
$parseErrors = $null
[System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$parseErrors) | Out-Null
if ($parseErrors.Count -gt 0) {
    Write-Host ("Found {0} PowerShell parse error(s):" -f $parseErrors.Count) -ForegroundColor Red
    foreach ($parseError in $parseErrors) {
        Write-Host ("Line {0}, column {1}: {2}" -f $parseError.Extent.StartLineNumber, $parseError.Extent.StartColumnNumber, $parseError.Message) -ForegroundColor Yellow
    }
    exit 1
}
Write-Host 'PowerShell syntax check passed.' -ForegroundColor Green

# Also verify that Windows PowerShell can load the UI Automation assemblies and
# that its C# compiler can resolve their types (the failure reported in v0.2.4).
try {
    Add-Type -AssemblyName UIAutomationClient -ErrorAction Stop
    Add-Type -AssemblyName UIAutomationTypes -ErrorAction Stop
    $uiaClientPath = [System.Windows.Automation.AutomationElement].Assembly.Location
    $uiaTypesPath = [System.Windows.Automation.ControlType].Assembly.Location
    if ([string]::IsNullOrWhiteSpace($uiaClientPath) -or [string]::IsNullOrWhiteSpace($uiaTypesPath)) {
        throw 'UI Automation assembly paths could not be resolved.'
    }
    $probeSource = @'
using System;
using System.Windows.Automation;
public static class LocalChatSwarmUiaReferenceProbe {
    public static string GetRootName() {
        AutomationElement root = AutomationElement.RootElement;
        return root == null ? String.Empty : (root.Current.Name ?? String.Empty);
    }
}
'@
    Add-Type -ReferencedAssemblies @($uiaClientPath, $uiaTypesPath) -TypeDefinition $probeSource -Language CSharp -ErrorAction Stop | Out-Null

    # Also compile the actual C# helper embedded in the main application. This
    # catches C# / PInvoke regressions before the WinForms UI is launched.
    $appSource = Get-Content -LiteralPath $scriptPath -Raw -Encoding UTF8
    $helperMatch = [Regex]::Match($appSource, "(?s)-TypeDefinition\s+@'(?<code>.*?)\r?\n'@")
    if (-not $helperMatch.Success) { throw 'Could not locate the embedded NativeWindows C# helper in LocalChatSwarm.ps1.' }
    $helperSource = $helperMatch.Groups['code'].Value
    Add-Type -ReferencedAssemblies @($uiaClientPath, $uiaTypesPath) -TypeDefinition $helperSource -Language CSharp -ErrorAction Stop | Out-Null

    Write-Host 'Windows UI Automation references and application C# helper compilation passed.' -ForegroundColor Green

    # Exercise the actual artifact parser extracted from the application source.
    # This catches the trailing-backslash issue reported for SWARM_FILE PATH/ACTION
    # headers without loading the full WinForms application.
    $appTokens = $null
    $appParseErrors = $null
    $appAst = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$appTokens, [ref]$appParseErrors)
    $artifactFunction = $appAst.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-SwarmFileArtifacts' }, $true)
    if ($null -eq $artifactFunction) { throw 'Could not locate Get-SwarmFileArtifacts in the application source.' }

    $protocolTestRoot = Join-Path $env:TEMP ('LocalChatSwarm_ProtocolTest_' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $protocolTestRoot -Force | Out-Null
    try {
        $script:ProjectRoot = $protocolTestRoot
        function Add-Log { param([string]$Message) }
        . ([scriptblock]::Create($artifactFunction.Extent.Text))

        $fixture = @'
@@@SWARM_FILE_BEGIN@@@\
PATH: SWARM_TEST_ARCHITECTURE.md\
ACTION: ADD\
CONTENT_BEGIN\
# Architecture test\
A literal trailing backslash inside file content must survive. \
CONTENT_END\
@@@SWARM_FILE_END@@@\

@@@SWARM_FILE_BEGIN@@@
PATH: docs\SWARM_TEST_PERFORMANCE\.md
ACTION:ADD
CONTENT_BEGIN
# Performance test
CONTENT_END
@@@SWARM_FILE_END@@@
'@
        $parsedArtifacts = @(Get-SwarmFileArtifacts -Text $fixture)
        if ($parsedArtifacts.Count -ne 2) { throw "Artifact parser test expected 2 artifacts but parsed $($parsedArtifacts.Count)." }
        if ($parsedArtifacts[0].Path -ne 'SWARM_TEST_ARCHITECTURE.md' -or $parsedArtifacts[0].Action -ne 'ADD') {
            throw 'Artifact parser did not normalize trailing backslashes on PATH/ACTION headers.'
        }
        if ($parsedArtifacts[1].Path -ne 'docs/SWARM_TEST_PERFORMANCE.md' -or $parsedArtifacts[1].Action -ne 'ADD') {
            throw 'Artifact parser did not normalize compact ACTION:ADD or an escaped filename period.'
        }
        if ($parsedArtifacts[0].Content -notmatch 'survive\. \\') {
            throw 'Artifact parser unexpectedly changed meaningful trailing backslashes inside file CONTENT.'
        }
        Write-Host 'SWARM_FILE protocol tests passed (trailing header slashes, compact ACTION, escaped extension dots, content preservation).' -ForegroundColor Green

        # Exercise explicit and legacy missing-source request parsing against a
        # temporary project tree. This validates the local context handoff used
        # when a Lead/worker names files that were listed but not embedded.
        $requestFunction = $appAst.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-SwarmFileRequests' }, $true)
        $pathFunction = $appAst.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'ConvertTo-ProjectRelativePaths' }, $true)
        if ($null -eq $requestFunction -or $null -eq $pathFunction) { throw 'Could not locate Get-SwarmFileRequests or ConvertTo-ProjectRelativePaths in the application source.' }
        New-Item -ItemType Directory -Path (Join-Path $protocolTestRoot 'Services') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $protocolTestRoot 'CullingService.cs') -Value 'class CullingService {}' -Encoding UTF8
        $largeFixtureLines = 1..300 | ForEach-Object { "// fixture line $_" }
        Set-Content -LiteralPath (Join-Path $protocolTestRoot 'Services/TextureStreamingService.cs') -Value $largeFixtureLines -Encoding UTF8
        function Ensure-Project { if (-not $script:ProjectRoot -or -not (Test-Path -LiteralPath $script:ProjectRoot -PathType Container)) { throw 'Protocol test project root is unavailable.' } }
        . ([scriptblock]::Create($pathFunction.Extent.Text))
        . ([scriptblock]::Create($requestFunction.Extent.Text))

        $explicitRequest = @'
@@@SWARM_NEED_FILES_BEGIN@@@\
REASON: Verify the service implementation and inspect a bounded source excerpt.\
PATH: CullingService.cs\
PATH: Services\TextureStreamingService.cs | LINES: 120-220\
@@@SWARM_NEED_FILES_END@@@\
'@
        $parsedRequest = Get-SwarmFileRequests -Text $explicitRequest
        if ($parsedRequest.Files.Count -ne 2) { throw "Explicit file-request test expected 2 paths but parsed $($parsedRequest.Files.Count)." }
        if ($parsedRequest.Files[0].Path -ne 'CullingService.cs') { throw 'Explicit file-request parser did not normalize the first path.' }
        if ($parsedRequest.Files[1].Path -ne 'Services\TextureStreamingService.cs' -or $parsedRequest.Files[1].StartLine -ne 120 -or $parsedRequest.Files[1].EndLine -ne 220) {
            throw 'Explicit file-request parser did not preserve the requested source path and line range.'
        }

        $legacyRequest = @'
### Required context to continue
1. `CullingService.cs` — complete source.
2. `Services/TextureStreamingService.cs` — complete source.
### Final disposition
NO PATCH — awaiting additional source context.
'@
        $parsedLegacyRequest = Get-SwarmFileRequests -Text $legacyRequest
        if ($parsedLegacyRequest.Files.Count -ne 2) { throw "Legacy missing-context test expected 2 paths but parsed $($parsedLegacyRequest.Files.Count)." }
        Write-Host 'SWARM_NEED_FILES tests passed (explicit marker, trailing slashes, line ranges, legacy missing-context reports).' -ForegroundColor Green

        # Exercise the actual per-agent workspace functions against a temporary
        # local Git repository with an active subfolder. Every agent must receive
        # a different local clone, the same pinned HEAD, and no configured remote.
        $gitCommand = Get-Command git.exe -ErrorAction SilentlyContinue
        if (-not $gitCommand) { $gitCommand = Get-Command git -ErrorAction SilentlyContinue }
        if (-not $gitCommand) {
            Write-Host 'Per-agent clone integration test skipped: Git executable not found on PATH.' -ForegroundColor Yellow
        }
        else {
            $cloneFunctionNames = @(
                'ConvertTo-WindowsCommandLineArgument',
                'Invoke-GitCapture',
                'Get-GitRepositoryRoot',
                'Get-AgentRepositoryInfo',
                'Initialize-SwarmWorkspaceSet',
                'Get-SafeName',
                'Ensure-AgentWorkspace'
            )
            foreach ($functionName in $cloneFunctionNames) {
                $functionAst = $appAst.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName }, $true)
                if ($null -eq $functionAst) { throw "Could not locate $functionName for per-agent clone integration test." }
                . ([scriptblock]::Create($functionAst.Extent.Text))
            }

            $agentCloneTestRoot = Join-Path $env:TEMP ('LocalChatSwarm_AgentCloneTest_' + [Guid]::NewGuid().ToString('N'))
            $sourceRepoRoot = Join-Path $agentCloneTestRoot 'source-repository'
            $activeProjectRoot = Join-Path $sourceRepoRoot 'FPSBooster'
            New-Item -ItemType Directory -Path $activeProjectRoot -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $activeProjectRoot 'Plugin.cs') -Value 'public sealed class Plugin {}' -Encoding UTF8
            Set-Content -LiteralPath (Join-Path $activeProjectRoot 'FPSBooster.csproj') -Value '<Project />' -Encoding UTF8

            $script:ProjectRoot = $activeProjectRoot
            $script:DataRoot = Join-Path $agentCloneTestRoot 'data'
            $script:GitHubRepositoryUrl = 'https://github.com/example/MeowyUtils'
            $script:AgentWorkspaceRoot = ''
            $script:AgentWorkspaces = @{}
            $script:AgentBaselineCommit = ''
            $script:AgentRepositoryRoot = ''
            $script:AgentProjectRelativePath = ''

            $gitResult = Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'init')
            if ($gitResult.ExitCode -ne 0) { throw "Per-agent clone test Git init failed: $($gitResult.Output)" }
            $gitResult = Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'config','user.name','LocalChat Swarm Test')
            if ($gitResult.ExitCode -ne 0) { throw "Per-agent clone test Git user.name configuration failed: $($gitResult.Output)" }
            $gitResult = Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'config','user.email','localchat-swarm-test@example.invalid')
            if ($gitResult.ExitCode -ne 0) { throw "Per-agent clone test Git user.email configuration failed: $($gitResult.Output)" }
            $gitResult = Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'add','--all')
            if ($gitResult.ExitCode -ne 0) { throw "Per-agent clone test Git add failed: $($gitResult.Output)" }
            $gitResult = Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'commit','-m','test baseline')
            if ($gitResult.ExitCode -ne 0) { throw "Per-agent clone test Git commit failed: $($gitResult.Output)" }
            $expectedHead = (Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'rev-parse','HEAD')).StdOut.Trim()
            Initialize-SwarmWorkspaceSet
            $cloneRoles = @('Lead','Worker 1','Merge Manager')
            $cloneResults = @()
            foreach ($cloneRole in $cloneRoles) { $cloneResults += Ensure-AgentWorkspace -Role $cloneRole }
            $distinctCloneRoots = @($cloneResults | ForEach-Object { $_.RepositoryRoot } | Select-Object -Unique)
            if ($distinctCloneRoots.Count -ne $cloneRoles.Count) { throw 'Per-agent clone test found shared repository roots; each role must have its own clone.' }
            foreach ($cloneResult in $cloneResults) {
                if ($cloneResult.Commit -ne $expectedHead) { throw "Per-agent clone test found mismatched commit for $($cloneResult.Role)." }
                if (-not $cloneResult.IsClone -or -not $cloneResult.IsIsolated) { throw "Per-agent clone test did not create an isolated Git clone for $($cloneResult.Role)." }
                if (-not (Test-Path -LiteralPath (Join-Path $cloneResult.ProjectRoot 'Plugin.cs') -PathType Leaf)) { throw "Active FPSBooster subfolder was not preserved in $($cloneResult.Role)'s clone." }
                $remoteCheck = Invoke-GitCapture -Arguments @('-C',$cloneResult.RepositoryRoot,'remote')
                if ($remoteCheck.ExitCode -ne 0 -or -not [string]::IsNullOrWhiteSpace($remoteCheck.StdOut)) { throw "$($cloneResult.Role)'s clone still has a Git remote configured." }
                $roleFolder = Split-Path -Path $cloneResult.RepositoryRoot -Parent
                $manifestPath = Join-Path $roleFolder 'workspace.json'
                if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "$($cloneResult.Role)'s clone manifest was not created." }
                $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
                if ($manifest.PinnedCommit -ne $expectedHead -or $manifest.RemoteConfigured -ne $false) { throw "$($cloneResult.Role)'s clone manifest has incorrect commit or remote metadata." }
            }
            $sourceStatus = Invoke-GitCapture -Arguments @('-C',$sourceRepoRoot,'status','--porcelain')
            if ($sourceStatus.ExitCode -ne 0 -or -not [string]::IsNullOrWhiteSpace($sourceStatus.StdOut)) { throw 'Creating agent clones unexpectedly modified the canonical source repository.' }
            $reusedLead = Ensure-AgentWorkspace -Role 'Lead'
            if ($reusedLead.RepositoryRoot -ne $cloneResults[0].RepositoryRoot) { throw 'Calling Ensure-AgentWorkspace twice created a second clone for the same agent role.' }
            Write-Host 'Per-agent clone integration tests passed (separate role clones, identical pinned HEAD, active subfolder preserved, no remotes, manifests, unchanged source, role reuse).' -ForegroundColor Green
            if (Test-Path -LiteralPath $agentCloneTestRoot) { Remove-Item -LiteralPath $agentCloneTestRoot -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    finally {
        if (Test-Path -LiteralPath $protocolTestRoot) { Remove-Item -LiteralPath $protocolTestRoot -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
catch {
    Write-Host 'Windows helper / protocol / agent-clone integration check failed:' -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor Yellow
    exit 1
}

exit 0
