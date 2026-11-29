# Compatible with Windows PowerShell 5.1 and PowerShell 7.
$ErrorActionPreference='Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'tools/TestEnvironment.ps1')
$repo=Split-Path $PSScriptRoot -Parent
$fixture=Join-Path $repo ('test-results/report-fixture-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$fixture/client","$fixture/server/metrics" -Force | Out-Null
$start=[DateTimeOffset]::Parse('2026-11-28T00:00:00Z')
@{name='SYNTHETIC DATA / REPORT LAYOUT TEST';botCount=2} | ConvertTo-Json | Write-Utf8File "$fixture/client/scenario.json"
@{startedUtc=$start.ToString('O');finishedUtc=$start.AddSeconds(20).ToString('O');completedBots=2;failedBots=0;cancelledBots=0;results=@()} | ConvertTo-Json | Write-Utf8File "$fixture/client/summary.json"
$botRows=@(); $processRows=@(); $serverRows=@()
for ($i=0;$i -le 20;$i++) {
    $utc=$start.AddSeconds($i).ToString('O')
    $botRows+=[pscustomobject]@{utc=$utc;echoRttMs=10+$i;lastSnapshotIntervalMs=100+$i;connectionSnapshotCount=$i+1}
    $processRows+=[pscustomobject]@{utc=$utc;cpuPercentOneCore=15+$i;workingSetBytes=100MB+$i*1MB}
    $serverRows+=[pscustomobject]@{utc=$utc;lastTickMs=2+$i/10.0;ticks=$i*30;overruns=100+[Math]::Floor($i/5);physicsStepMsTotal=$i*20;simulationMsTotal=$i*30;snapshotEnqueueMsTotal=$i*5;cpuPercentOneCore=20+$i;workingSetBytes=200MB+$i*1MB}
}
$botRows | Export-Csv "$fixture/client/bots.csv" -NoTypeInformation
$processRows | Export-Csv "$fixture/client/process.csv" -NoTypeInformation
$serverRows | Export-Csv "$fixture/server/metrics/server.csv" -NoTypeInformation
# An old server sample must not be included in the selected run window.
$old=$serverRows[0].PSObject.Copy(); $old.utc=$start.AddHours(-1).ToString('O'); $old.lastTickMs=999
$old | Export-Csv "$fixture/server/metrics/old.csv" -NoTypeInformation
# Rebuilding a non-default run must recover its tick budget and external CSV directory.
$external = Join-Path $fixture 'external'
New-Item -ItemType Directory -Path $external | Out-Null
Copy-Item "$fixture/server/metrics/server.csv" "$external/server.csv"
@{tickRate=60; serverMetrics=$external} | ConvertTo-Json | Write-Utf8File "$fixture/pipeline.json"
& "$repo/report.ps1" -RunDirectory $fixture
$rebuilt = Get-Content -Raw -Encoding UTF8 "$fixture/report/metrics.json" | ConvertFrom-Json
if ($rebuilt.tickRate -ne 60 -or $rebuilt.serverSources[0] -ne (Join-Path $external 'server.csv')) { throw 'Rebuild lost original tick budget or server source.' }
if ($rebuilt.measuredTicks -ne 600 -or $rebuilt.tickOverruns -ne 4) { throw 'Overrun count included history outside the sampled interval.' }
Remove-Item -LiteralPath "$fixture/pipeline.json"
& "$repo/report.ps1" -RunDirectory $fixture
$metrics=Get-Content -Encoding UTF8 "$fixture/report/metrics.json" -Raw | ConvertFrom-Json
if ($metrics.serverSamples -ne 21 -or $metrics.sampledTickP95Ms -ne 3.9 -or $metrics.rttP95Ms -ne 29) { throw 'UTC filtering or nearest-rank percentile calculation failed.' }
if (!(Test-Path "$fixture/report/index.html") -or (Get-Item "$fixture/report/report.png").Length -lt 10000) { throw 'Report artifacts missing.' }
# Regenerate without server samples and with a baseline to verify missing-data and comparison paths.
New-Item -ItemType Directory "$fixture/empty-server" | Out-Null
& "$repo/report.ps1" -RunDirectory $fixture -ServerMetrics "$fixture/empty-server" -BaselineDirectory $fixture
$empty=Get-Content -Encoding UTF8 "$fixture/report/metrics.json" -Raw | ConvertFrom-Json
if ($empty.serverSamples -ne 0 -or $null -ne $empty.sampledTickP95Ms) { throw 'Missing data was fabricated.' }
if ($null -ne $empty.tickOverruns) { throw 'Absent overrun coverage was reported as zero.' }
& "$repo/report.ps1" -RunDirectory $fixture -ServerMetrics "$fixture/not-created.csv"
$missing = Get-Content -Raw -Encoding UTF8 "$fixture/report/metrics.json" | ConvertFrom-Json
if ($missing.clientSamples -ne 21 -or $missing.serverSamples -ne 0 -or $missing.warnings -notcontains 'Server CSV source could not be found.') { throw 'Client report was lost when the server CSV was unavailable.' }
& "$repo/report.ps1" -RunDirectory $fixture
Write-Host "PASS report PNG/HTML, UTC filtering, percentiles, missing-data and baseline paths. SYNTHETIC fixture: $fixture"
