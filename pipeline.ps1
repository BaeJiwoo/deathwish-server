# Compatible with Windows PowerShell 5.1 and PowerShell 7.
[CmdletBinding()]
param(
    [string[]]$Scenarios,
    [ValidateRange(1,100)][int]$Repeat = 1,
    [ValidateSet('local','ec2')][string]$Target = 'local',
    [string]$ServerHost = '127.0.0.1',
    [ValidateRange(1,65535)][int]$Port = 7777,
    [string]$Config,
    [string]$ServerMetrics,
    [ValidateRange(1,240)][int]$TickRate = 30,
    [string]$BaselineDirectory,
    [switch]$Provision,
    [switch]$Deploy,
    [switch]$Cleanup
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/tools/TestEnvironment.ps1"
Assert-TestEnvironment -DotNet -LocalRuntime -Drawing
if (!$Scenarios) { $Scenarios = @(Join-Path $PSScriptRoot 'scenarios/movement.json') }
if (!$Config) { $Config = Join-Path $PSScriptRoot 'infra/ec2/config.json' }
if ($Provision -and $Deploy) { throw 'Use either -Provision or -Deploy.' }
if ($Target -ne 'ec2' -and ($Provision -or $Deploy -or $Cleanup)) { throw 'AWS lifecycle switches require -Target ec2.' }
if ($Target -eq 'ec2' -and ($PSBoundParameters.ContainsKey('ServerHost') -or $PSBoundParameters.ContainsKey('Port') -or $ServerMetrics)) { throw 'EC2 target uses the endpoint and metrics from Config.' }
if ($Target -eq 'ec2') {
    $Config = (Resolve-Path -LiteralPath $Config).ProviderPath
    $quotedConfig = "'" + $Config.Replace("'", "''") + "'"
    $collectCommand = "./infra.ps1 collect -Config $quotedConfig"
    $removeCommand = "./infra.ps1 down -Config $quotedConfig"
}
$scenarioPaths=@($Scenarios | ForEach-Object { (Resolve-Path -LiteralPath $_).Path })
if ($ServerMetrics) {
    $ServerMetrics = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ServerMetrics)
}
$project=Join-Path $PSScriptRoot 'mockclient/DeathWish.LoadTest'
& dotnet build $project -c Release -m:1 -nr:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Bot build failed.' }
$dll=Join-Path $project 'bin/Release/net10.0/DeathWish.LoadTest.dll'
foreach ($path in $scenarioPaths) {
    & dotnet $dll $path --validate
    if ($LASTEXITCODE -ne 0) { throw "Invalid scenario: $path" }
}
$batch=Join-Path $PSScriptRoot ('test-results/batch-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $batch | Out-Null
$runs=[System.Collections.Generic.List[object]]::new()
$exitCode=0
$endpoint=$null
$allDownloadsComplete=$true
$downloadPending=$false
try {
    if ($Target -eq 'ec2') {
        $settings=Get-Content -Encoding UTF8 -LiteralPath $Config -Raw | ConvertFrom-Json
        $TickRate=[int]$settings.tickRate
        $action=if ($Provision) {'up'} elseif ($Deploy) {'deploy'} else {'status'}
        $endpoint = & "$PSScriptRoot/infra.ps1" $action -Config $Config -PassThru
        if (!$endpoint.stackId -or !$endpoint.host -or !$endpoint.port) {
            throw 'The EC2 command did not return a verified stack and endpoint.'
        }
        if ($endpoint.tickRate) { $TickRate = [int]$endpoint.tickRate }
        $ServerHost=$endpoint.host; $Port=$endpoint.port
    }
    for ($round=1; $round -le $Repeat; $round++) {
        foreach ($path in $scenarioPaths) {
            $run=Join-Path $batch ('run-'+($runs.Count+1).ToString('000'))
            New-Item -ItemType Directory -Path $run | Out-Null
            $downloadPending = $Target -eq 'ec2'
            $state=[ordered]@{
                startedUtc=[DateTimeOffset]::UtcNow.ToString('O')
                finishedUtc=$null
                scenario=$path
                round=$round
                target=$Target
                tickRate=$TickRate
                serverMetrics=$ServerMetrics
                stackId=$endpoint.stackId
                instanceId=$endpoint.instanceId
                testExitCode=$null
                errors=@()
            }
            if ($Target -eq 'ec2') { $state['awsConfig'] = $Config }
            $state | ConvertTo-Json -Depth 6 | Write-Utf8File "$run/pipeline.json"
            try {
                & dotnet $dll $path $ServerHost $Port "$run/client"
                $state.testExitCode=$LASTEXITCODE
                if ($LASTEXITCODE -ne 0) { $exitCode=1 }
            } catch { $state.errors+= "Test: $($_.Exception.Message)"; $exitCode=1 }
            $state.finishedUtc=[DateTimeOffset]::UtcNow.ToString('O')
            if ($Target -eq 'ec2') {
                try {
                    & "$PSScriptRoot/infra.ps1" collect -Config $Config -CollectDirectory "$run/server" -ExpectedStackId $endpoint.stackId -CollectStartedUtc $state.startedUtc -CollectFinishedUtc $state.finishedUtc
                    $downloadPending=$false
                } catch {
                    $allDownloadsComplete=$false
                    $state.errors+="Collect: $($_.Exception.Message)"
                    $exitCode=1
                }
            }
            $state | ConvertTo-Json -Depth 6 | Write-Utf8File "$run/pipeline.json"
            try {
                $reportArgs=@{RunDirectory=$run; TickRate=$TickRate}
                if ($ServerMetrics) { $reportArgs.ServerMetrics=$ServerMetrics }
                if ($BaselineDirectory) { $reportArgs.BaselineDirectory=$BaselineDirectory }
                & "$PSScriptRoot/report.ps1" @reportArgs
            } catch { $state.errors+="Report: $($_.Exception.Message)"; $exitCode=1 }
            $state | ConvertTo-Json -Depth 6 | Write-Utf8File "$run/pipeline.json"
            $runs.Add([pscustomobject]@{directory=$run; scenario=$path; round=$round; testExitCode=$state.testExitCode; errors=$state.errors})
            if ($state.testExitCode -eq 130) { throw 'Test cancelled; remaining runs skipped.' }
        }
    }
} catch {
    $exitCode=1
    $_.Exception.Message | Write-Utf8File "$batch/batch-error.txt"
    Write-Warning $_.Exception.Message
} finally {
    if ($Cleanup) {
        if ($endpoint.stackId -and $allDownloadsComplete -and !$downloadPending -and $runs.Count -gt 0) {
            try { & "$PSScriptRoot/infra.ps1" down -Config $Config -ExpectedStackId $endpoint.stackId }
            catch {
                $exitCode=1
                $notice="Cleanup failed: $($_.Exception.Message)`nRetry: $removeCommand`nResources may still incur charges."
                $notice | Write-Utf8File "$batch/cleanup-error.txt"
                Write-Warning $notice
            }
        } else {
            $notice="Automatic cleanup skipped. Check if the test stack exists. Resources may still incur charges.`nRecover available results: $collectCommand`nRemove this stack: $removeCommand"
            $notice | Write-Utf8File "$batch/cleanup-error.txt"
            Write-Warning $notice
        }
    }
    ConvertTo-Json -InputObject @($runs.ToArray()) -Depth 6 | Write-Utf8File "$batch/runs.json"
    $links=@($runs | ForEach-Object {
        $name=Split-Path $_.directory -Leaf
        $resultPath = if (Test-Path -LiteralPath "$($_.directory)/report/index.html") { 'report/index.html' } else { 'pipeline.json' }
        "<li><a href='$name/$resultPath'>$name</a> — round $($_.round), exit $($_.testExitCode), pipeline errors $($_.errors.Count)</li>"
    }) -join ''
    "<!doctype html><meta charset='utf-8'><title>DeathWish batch</title><h1>DeathWish batch / exit $exitCode</h1><ul>$links</ul><p>See runs.json, batch-error.txt or cleanup-error.txt when present.</p>" | Write-Utf8File "$batch/index.html"
    Write-Host "Batch results: $batch/index.html"
}
exit $exitCode
