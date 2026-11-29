# Compatible with Windows PowerShell 5.1 and PowerShell 7.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RunDirectory,
    [string]$ServerMetrics,
    [string]$BaselineDirectory,
    [ValidateRange(1,240)][int]$TickRate = 30
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/tools/TestEnvironment.ps1"
Assert-TestEnvironment -Drawing
$root = (Resolve-Path -LiteralPath $RunDirectory).Path
$client = if (Test-Path "$root/client") { "$root/client" } else { $root }
$out = Join-Path $root 'report'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$warnings = [System.Collections.Generic.List[string]]::new()
function Read-Json($Path) {
    if (Test-Path -LiteralPath $Path) { return Get-Content -Encoding UTF8 -LiteralPath $Path -Raw | ConvertFrom-Json }
    return $null
}
$summary = Read-Json "$client/summary.json"
$scenario = Read-Json "$client/scenario.json"
$pipeline = Read-Json "$root/pipeline.json"
if (!$PSBoundParameters.ContainsKey('TickRate') -and $pipeline.tickRate) { $TickRate = [int]$pipeline.tickRate }
if (!$PSBoundParameters.ContainsKey('ServerMetrics') -and $pipeline.serverMetrics) {
    $ServerMetrics = $pipeline.serverMetrics
    if (![IO.Path]::IsPathRooted($ServerMetrics)) { $ServerMetrics = Join-Path $root $ServerMetrics }
}
$start = if ($summary) { ([DateTimeOffset]$summary.startedUtc).ToUniversalTime() } elseif ($pipeline) { ([DateTimeOffset]$pipeline.startedUtc).ToUniversalTime() } else { throw 'summary.json or pipeline.json is required.' }
$end = if ($summary) { ([DateTimeOffset]$summary.finishedUtc).ToUniversalTime() } elseif ($pipeline.finishedUtc) { ([DateTimeOffset]$pipeline.finishedUtc).ToUniversalTime() } else { [DateTimeOffset]::UtcNow }
$duration = [Math]::Max(0.01, ($end - $start).TotalSeconds)
function Read-Rows($Path, [string[]]$Fields) {
    if (!(Test-Path -LiteralPath $Path)) { return }
    $invalidRows = 0
    Import-Csv -Encoding UTF8 -LiteralPath $Path | ForEach-Object {
        $row = $_
        try {
            $time = [DateTimeOffset]::Parse($row.utc, [Globalization.CultureInfo]::InvariantCulture)
            if ($time -lt $start -or $time -gt $end) { return }
            $values = @{}
            foreach ($field in $Fields) {
                $number = 0.0
                if (![double]::TryParse($row.$field, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$number) -or ([double]::IsNaN($number) -or [double]::IsInfinity($number))) { throw 'Invalid numeric field' }
                $values[$field] = $number
            }
            [pscustomobject]@{ Time=($time-$start).TotalSeconds; Values=$values; Source=$Path }
        } catch { $invalidRows++ }
    }
    if ($invalidRows) { $warnings.Add("Skipped $invalidRows malformed rows in $([IO.Path]::GetFileName($Path)).") }
}
# A long test can contain millions of client records. Keep only the numeric samples needed for exact percentiles.
$rttSamples = [Collections.Generic.List[double]]::new()
$rttBySecond = @{}
$snapshotBySecond = @{}
Read-Rows "$client/bots.csv" @('echoRttMs','lastSnapshotIntervalMs','connectionSnapshotCount') | ForEach-Object {
    $second = [long][Math]::Floor($_.Time)
    if (!$rttBySecond.ContainsKey($second)) { $rttBySecond[$second] = [Collections.Generic.List[double]]::new() }
    $rtt = $_.Values.echoRttMs
    $rttBySecond[$second].Add($rtt)
    $rttSamples.Add($rtt)
    if ($_.Values.connectionSnapshotCount -gt 1) {
        if (!$snapshotBySecond.ContainsKey($second)) { $snapshotBySecond[$second] = [Collections.Generic.List[double]]::new() }
        $snapshotBySecond[$second].Add($_.Values.lastSnapshotIntervalMs)
    }
}
$local = @(Read-Rows "$client/process.csv" @('cpuPercentOneCore','workingSetBytes'))
if (!$ServerMetrics -and (Test-Path "$root/server/metrics")) { $ServerMetrics = "$root/server/metrics" }
$servers = @()
if ($ServerMetrics -and (Test-Path -LiteralPath $ServerMetrics)) {
    $source = Get-Item -LiteralPath $ServerMetrics
    $files = if ($source.PSIsContainer) { @(Get-ChildItem -LiteralPath $source.FullName -Filter *.csv -Recurse) } else { @($source) }
    $servers = @(foreach ($file in $files) {
        Read-Rows $file.FullName @('lastTickMs','ticks','overruns','physicsStepMsTotal','simulationMsTotal','snapshotEnqueueMsTotal','cpuPercentOneCore','workingSetBytes')
    })
} elseif ($ServerMetrics) {
    $warnings.Add('Server CSV source could not be found.')
}
$servers = @($servers | Sort-Object Time)
if (!$summary) { $warnings.Add('No client summary: run did not finish normally.') }
if (!$rttSamples.Count) { $warnings.Add('No RTT/snapshot samples. This is not a successful performance measurement.') }
if (!$servers.Count) { $warnings.Add('No server samples in the run UTC window. Server panels are unavailable.') }
if ($servers.Count) { $warnings.Add('Server and local UTC clocks must be synchronized. Tick values are 1-second samples, not every tick.') }
function Percentile([double[]]$Values, [double]$P) {
    if (!$Values.Count) { return $null }
    [Array]::Sort($Values)
    return $Values[[int][Math]::Ceiling($P*$Values.Length)-1]
}
function Series($Rows, $Field, $Label, $Color, $Scale=1.0) {
    return @{ Label=$Label; Color=$Color; Points=@($Rows | ForEach-Object { [pscustomobject]@{ X=[double]$_.Time; Y=([double]$_.Values[$Field]*[double]$Scale); Source=$_.Source } }) }
}
function Aggregate-Bots($Field, $Buckets) {
    foreach ($second in $Buckets.Keys) {
        [pscustomobject]@{ Time=$second; Values=@{ $Field=(Percentile $Buckets[$second].ToArray() 0.95) } }
    }
}
$costs = [Collections.Generic.List[object]]::new()
$countedTicks = 0L
$countedOverruns = 0L
foreach ($group in ($servers | Group-Object Source)) {
    $ordered = @($group.Group | Sort-Object Time)
    for ($i=1; $i -lt $ordered.Count; $i++) {
        $a=$ordered[$i-1]; $b=$ordered[$i]; $dt=$b.Time-$a.Time
        if ($dt -le 0 -or $b.Values.ticks -lt $a.Values.ticks) { continue }
        $physics=$b.Values.physicsStepMsTotal-$a.Values.physicsStepMsTotal
        $simulation=$b.Values.simulationMsTotal-$a.Values.simulationMsTotal
        $snapshot=$b.Values.snapshotEnqueueMsTotal-$a.Values.snapshotEnqueueMsTotal
        if ($physics -lt 0 -or $simulation -lt 0 -or $snapshot -lt 0) { continue }
        $costs.Add([pscustomobject]@{ Time=$b.Time; Source=$group.Name; Values=@{physics=$physics/$dt; other=[Math]::Max(0.0,$simulation-$physics)/$dt; snapshot=$snapshot/$dt} })
        $tickDelta = [long]($b.Values.ticks - $a.Values.ticks)
        $overrunDelta = [long]($b.Values.overruns - $a.Values.overruns)
        if ($overrunDelta -ge 0 -and $overrunDelta -le $tickDelta) {
            $countedTicks += $tickDelta
            $countedOverruns += $overrunDelta
        }
    }
}
$rttP95 = Percentile $rttSamples.ToArray() 0.95
$tickP95 = Percentile @($servers | ForEach-Object { $_.Values.lastTickMs }) 0.95
$status = if (!$summary) { 'INCOMPLETE' } elseif ($summary.failedBots -gt 0) { 'FAILED' } elseif ($summary.cancelledBots -gt 0) { 'CANCELLED' } else { 'COMPLETED' }
if ($pipeline.errors.Count -gt 0) { $status = 'PIPELINE ERROR' }
$data = [ordered]@{
    schemaVersion=1; name=$scenario.name; status=$status; startedUtc=$start.ToString('O'); finishedUtc=$end.ToString('O')
    botCount=$scenario.botCount; completedBots=$summary.completedBots; failedBots=$summary.failedBots
    rttP95Ms=$rttP95; sampledTickP95Ms=$tickP95; tickRate=$TickRate; clientSamples=$rttSamples.Count; serverSamples=$servers.Count
    measuredTicks=if ($countedTicks) { $countedTicks } else { $null }
    tickOverruns=if ($countedTicks) { $countedOverruns } else { $null }
    scenarioSha256=if ($scenario) { (Get-FileHash "$client/scenario.json" -Algorithm SHA256).Hash } else { $null }
    warnings=@($warnings | Select-Object -Unique); serverSources=@($servers.Source | Select-Object -Unique)
}
$baseline = if ($BaselineDirectory) { Read-Json (Join-Path $BaselineDirectory 'report/metrics.json') } else { $null }
if ($BaselineDirectory -and !$baseline) { $warnings.Add('Baseline report/metrics.json not found.') }
if ($baseline -and ($baseline.scenarioSha256 -ne $data.scenarioSha256 -or $baseline.tickRate -ne $TickRate)) { $warnings.Add('Baseline settings differ. Values are descriptive, not a like-for-like performance verdict.') }
$data.warnings=@($warnings | Select-Object -Unique)
$data | ConvertTo-Json -Depth 8 | Write-Utf8File "$out/metrics.json"

$bitmap = [Drawing.Bitmap]::new(1600,1780)
$graphics = [Drawing.Graphics]::FromImage($bitmap)
$graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$graphics.Clear([Drawing.ColorTranslator]::FromHtml('#0b1220'))
function Text($Value, $X, $Y, $Size=16, $Color='#e2e8f0') {
    $font=[Drawing.Font]::new('Segoe UI',[single]$Size)
    $brush=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Color))
    try { $graphics.DrawString([string]$Value,$font,$brush,[single]$X,[single]$Y) } finally { $font.Dispose(); $brush.Dispose() }
}
function Line($X1,$Y1,$X2,$Y2,$Color,$Width=1) {
    $pen=[Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml($Color),[single]$Width)
    try { $graphics.DrawLine($pen,[single]$X1,[single]$Y1,[single]$X2,[single]$Y2) } finally { $pen.Dispose() }
}
function Chart($Title,$Unit,$X,$Y,$Series,$Threshold=0) {
    Text $Title $X $Y 20
    $left=$X+55; $top=$Y+90; $width=620; $height=225
    $all=@($Series | ForEach-Object { $_.Points } | ForEach-Object { $_.Y })
    if (!$all.Count) { Text 'NO MEASURED DATA' ($left+120) ($top+90) 20 '#64748b'; return }
    $maximum=[Math]::Max(0.001,[Math]::Max([double]($all | Measure-Object -Maximum).Maximum,[double]$Threshold)*1.15)
    for ($j=0; $j -le 4; $j++) {
        $yp=$top+$height-$j*$height/4
        Line $left $yp ($left+$width) $yp '#263449'
        Text ('{0:0.#}' -f ($maximum*$j/4)) ($X+2) ($yp-10) 11 '#94a3b8'
    }
    Text $Unit $left ($top-27) 11 '#94a3b8'
    Text '0 s' $left ($top+$height+10) 11 '#94a3b8'
    Text ('{0:0.0} s' -f $duration) ($left+$width-60) ($top+$height+10) 11 '#94a3b8'
    if ($Threshold -gt 0) { Line $left ($top+$height-$Threshold/$maximum*$height) ($left+$width) ($top+$height-$Threshold/$maximum*$height) '#f87171' 2 }
    $legend=0
    foreach ($s in $Series) {
        Text $s.Label ($left+$legend*205) ($Y+35) 11 $s.Color
        $legend++
        $previous=$null
        foreach ($point in ($s.Points | Sort-Object X)) {
            $px=$left+(Limit-UnitInterval ($point.X/$duration))*$width
            $py=$top+$height-(Limit-UnitInterval ($point.Y/$maximum))*$height
            if ($previous -and $point.Source -eq $previousSource) { Line $previous[0] $previous[1] $px $py $s.Color 2 }
            Line $px $py ($px+1) ($py+1) $s.Color 3
            $previous=@($px,$py)
            $previousSource=$point.Source
        }
    }
}
try {
    Text 'DEATHWISH / TEST REPORT' 55 35 30
    Text "$($scenario.name) | $status" 55 90 23 $(if ($status -eq 'COMPLETED') {'#34d399'} else {'#fb923c'})
    Text ($start.ToString('yyyy-MM-dd HH:mm:ss') + ' UTC  |  ' + ('{0:0.00}' -f $duration) + ' seconds') 55 135 15 '#94a3b8'
    Text "Bots: $($scenario.botCount)   Completed: $($summary.completedBots)   Failed: $($summary.failedBots)" 55 180 19
    $overrunsLabel = if ($countedTicks) { "$countedOverruns / $countedTicks" } else { 'unavailable' }
    Text "RTT samples: $($rttSamples.Count)    Server samples: $($servers.Count)    Target tick: $TickRate Hz    Measured tick overruns: $overrunsLabel" 55 220 17 '#94a3b8'
    Chart '01 / Echo round-trip latency' 'ms / p95 per second' 55 285 @((Series @(Aggregate-Bots 'echoRttMs' $rttBySecond) 'echoRttMs' 'Bots p95' '#38bdf8'))
    Chart '02 / Snapshot receive interval' 'ms / p95 per second' 825 285 @((Series @(Aggregate-Bots 'lastSnapshotIntervalMs' $snapshotBySecond) 'lastSnapshotIntervalMs' 'Receive gap p95' '#a78bfa'))
    Chart '03 / Server tick samples' 'ms / red = tick budget' 55 690 @((Series $servers 'lastTickMs' 'Sampled tick' '#34d399')) (1000.0/$TickRate)
    Chart '04 / CPU usage' '% / one core = 100%' 825 690 @((Series $local 'cpuPercentOneCore' 'Local bots' '#38bdf8'),(Series $servers 'cpuPercentOneCore' 'Server' '#fb923c'))
    Chart '05 / Working set memory' 'MiB' 55 1095 @((Series $local 'workingSetBytes' 'Local bots' '#38bdf8' (1.0/1MB)),(Series $servers 'workingSetBytes' 'Server' '#fb923c' (1.0/1MB)))
    Chart '06 / Server processing cost' 'ms per second / disjoint scopes' 825 1095 @((Series $costs 'physics' 'Physics step' '#34d399'),(Series $costs 'other' 'Other simulation' '#a78bfa'),(Series $costs 'snapshot' 'Snapshot enqueue' '#fb923c'))
    Text 'MEASUREMENT NOTES' 55 1510 18
    $y=1550
    foreach ($warning in @($data.warnings | Select-Object -First 4)) { Text $warning 55 $y 13 '#fbbf24'; $y+=30 }
    Text 'Echo RTT is not input-application latency. Missing data is never replaced with zero.' 55 1690 13 '#94a3b8'
    $bitmap.Save("$out/report.png",[Drawing.Imaging.ImageFormat]::Png)
} finally { $graphics.Dispose(); $bitmap.Dispose() }

function Escape($Value) { [Net.WebUtility]::HtmlEncode([string]$Value) }
$errors = @($summary.results | Where-Object error | ForEach-Object {
    $phaseIndex = $_.failedPhaseIndex
    $phase = 'Unavailable'
    if ($null -ne $phaseIndex -and $phaseIndex -ge 0 -and $phaseIndex -lt $scenario.phases.Count) {
        $phase = $scenario.phases[$phaseIndex].name
    }
    "<tr><td>$(Escape $_.botId)</td><td>$(Escape $_.roomId)</td><td>$(Escape $phase)</td><td>$(Escape $_.error)</td></tr>"
}) -join ''
$notes = @($data.warnings | ForEach-Object { "<li>$(Escape $_)</li>" }) -join ''
$pipelineErrors = @($pipeline.errors | ForEach-Object { "<li>$(Escape $_)</li>" }) -join ''
$comparison = ''
if ($baseline) {
    $comparison='<h2>Baseline comparison (raw values)</h2><table><tr><th>Metric</th><th>Baseline</th><th>Current</th></tr>'
    foreach ($field in @('status','botCount','failedBots','rttP95Ms','sampledTickP95Ms','tickOverruns','measuredTicks','serverSamples')) {
        $comparison+="<tr><td>$field</td><td>$(Escape $baseline.$field)</td><td>$(Escape $data[$field])</td></tr>"
    }
    $comparison+='</table><p>Tick p95 describes sampled ticks only. No automatic performance verdict.</p>'
}
@"
<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>DeathWish test report</title>
<style>body{background:#0b1220;color:#e2e8f0;font:16px system-ui;max-width:1200px;margin:30px auto;padding:20px}img{width:100%}a{color:#38bdf8}table{width:100%;border-collapse:collapse}td,th{padding:12px;border-bottom:1px solid #334155;text-align:left}li{margin:10px 0;color:#fbbf24}</style>
<h1>$(Escape $scenario.name) / $(Escape $status)</h1><a href="report.png">Download PNG</a> · <a href="metrics.json">Report data</a>
<p>UTC window: $(Escape $start.ToString('O')) — $(Escape $end.ToString('O'))</p>
<img src="report.png" alt="Six panels showing measured latency, snapshot interval, server ticks, CPU, memory and processing costs">
<h2>Data quality</h2><ul>$notes$pipelineErrors</ul>$comparison
<h2>Bot errors</h2><table><tr><th>Bot</th><th>Room</th><th>Phase</th><th>Error</th></tr>$errors</table>
<p>Graphs use only measurements in this run's UTC window. Phase start times differ per bot. Server UTC must match the local clock. Rebuild the report from retained CSV files at any time.</p></html>
"@ | Write-Utf8File "$out/index.html"
Write-Host "Report: $out/report.png"
