# Exercises real batch orchestration with a simulated EC2 stack and no external resources.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. "$repo/tools/TestEnvironment.ps1"
$fixture = Join-Path $repo ('test-results/cleanup-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path "$fixture/tools" | Out-Null
Copy-Item "$repo/pipeline.ps1" $fixture
Copy-Item "$repo/tools/TestEnvironment.ps1" "$fixture/tools"
$config = Join-Path $fixture "tester's run config.json"
'{"tickRate":30}' | Write-Utf8File $config
$scenario = Join-Path $repo 'scenarios/smoke.json'

function dotnet {
    $global:LASTEXITCODE = 0
    if ($args -contains '--version') { '10.0.404'; return }
    if ($args -contains '--list-runtimes') { 'Microsoft.NETCore.App 10.0.4 [fixture]'; return }
    if ($args -contains '--validate' -or $args -contains 'build') { return }
    if ($case -eq 'bot-failure') { $global:LASTEXITCODE = 1 }
}
$infra = {
    param($Action,$Config,[switch]$PassThru,$CollectDirectory,$ExpectedStackId,$CollectStartedUtc,$CollectFinishedUtc)
    Add-Content "$PSScriptRoot/calls.txt" $Action
    if ($Action -eq 'status') {
        if ($case -eq 'setup-failure') { throw 'fixture setup failure' }
        if (!$PassThru) { throw 'Expected direct endpoint output.' }
        return [pscustomobject]@{host='127.0.0.1';port=7777;stackId='fixture-stack';instanceId='i-test';tickRate=60}
    }
    if ($ExpectedStackId -ne 'fixture-stack') { throw 'Missing verified stack identity.' }
    if ($Action -eq 'collect') {
        if (!$CollectStartedUtc -or !$CollectFinishedUtc) { throw 'Missing collection window.' }
        if ($case -eq 'collect-failure') { throw 'fixture collection failure' }
    }
    if ($Action -eq 'down' -and $case -eq 'cleanup-failure') { throw 'fixture cleanup failure' }
}
$infra.ToString() | Write-Utf8File "$fixture/infra.ps1"
'param($RunDirectory,$TickRate) if ($TickRate -ne 60) { throw "Did not use running server tick rate." }' | Write-Utf8File "$fixture/report.ps1"
$checkedBatches = @()
$quotedConfig = "'" + $config.Replace("'", "''") + "'"
foreach ($case in @('success','setup-failure','collect-failure','bot-failure','cleanup-failure')) {
    [IO.File]::WriteAllText("$fixture/calls.txt",'')
    & "$fixture/pipeline.ps1" -Target ec2 -Cleanup -Scenarios $scenario -Config $config
    $observedExit = $LASTEXITCODE
    $expectedExit = if ($case -eq 'success') { 0 } else { 1 }
    $expected = switch ($case) {
        'setup-failure' { 'status' }
        'collect-failure' { 'status,collect' }
        default { 'status,collect,down' }
    }
    $actual = (Get-Content "$fixture/calls.txt") -join ','
    if ($actual -ne $expected -or $observedExit -ne $expectedExit) {
        throw "Case $case returned $observedExit ($actual), expected $expectedExit ($expected)."
    }
    $newBatches = @(Get-ChildItem "$fixture/test-results" -Directory -Filter 'batch-*' | Where-Object { $_.Name -notin $checkedBatches })
    if ($newBatches.Count -ne 1) { throw "Expected one new batch for $case." }
    $checkedBatches += $newBatches[0].Name
    $notice = Join-Path $newBatches[0].FullName 'cleanup-error.txt'
    if ($case -in @('setup-failure','collect-failure','cleanup-failure')) {
        $message = Get-Content -LiteralPath $notice -Raw -Encoding UTF8
        if (!$message.Contains("./infra.ps1 down -Config $quotedConfig")) { throw "Missing stack-specific cleanup command for $case." }
        if ($case -ne 'cleanup-failure' -and !$message.Contains("./infra.ps1 collect -Config $quotedConfig")) { throw "Missing stack-specific recovery command for $case." }
    } elseif (Test-Path -LiteralPath $notice) { throw "Unexpected cleanup notice for $case." }
}
Write-Host 'PASS cleanup and recovery messages for success, bot, setup, collection and deletion failures.'
