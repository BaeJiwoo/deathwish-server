# Compatible with Windows PowerShell 5.1 and PowerShell 7.
[CmdletBinding()]
param(
    [string]$Scenario,
    [ValidateRange(1024,65535)][int]$Port = 17779,
    [ValidateRange(1,100)][int]$Repeat = 1
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/tools/TestEnvironment.ps1"
Assert-TestEnvironment -DotNet -LocalRuntime -Drawing
if (!$Scenario) { $Scenario = Join-Path $PSScriptRoot 'scenarios/smoke.json' }
$scenarioPath = (Resolve-Path -LiteralPath $Scenario).Path
& dotnet build "$PSScriptRoot/src/DeathWish.Server" -c Release -m:1 -nr:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Server build failed.' }
$session = Join-Path $PSScriptRoot ('test-results/local-server-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $session | Out-Null
$metrics = Join-Path $session 'server.csv'
$launch = New-Object Diagnostics.ProcessStartInfo
$launch.FileName = Join-Path $PSScriptRoot 'src/DeathWish.Server/bin/Release/net10.0/DeathWish.Server.exe'
$launch.WorkingDirectory = $PSScriptRoot
$launch.Arguments = "127.0.0.1 $Port"
$launch.UseShellExecute = $false
$launch.CreateNoWindow = $true
$launch.RedirectStandardInput = $true
$launch.RedirectStandardOutput = $true
$launch.RedirectStandardError = $true
$launch.EnvironmentVariables['SERVER_METRICS_PATH'] = $metrics
$launch.EnvironmentVariables['SERVER_ROOM_COUNT'] = '2'
$launch.EnvironmentVariables['SERVER_TICK_RATE'] = '30'
$launch.EnvironmentVariables['DEATHWISH_TEST_LIFETIME_STDIN'] = '1'

$server = New-Object Diagnostics.Process
$server.StartInfo = $launch
$started = $false
$logs = @()
$copies = @()
$testExit = 1
try {
    foreach ($name in @('server.log','server-error.log')) {
        $logs += [IO.FileStream]::new((Join-Path $session $name), [IO.FileMode]::CreateNew,
            [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite, 1, $true)
    }
    $started = $server.Start()
    $copies += $server.StandardOutput.BaseStream.CopyToAsync($logs[0])
    $copies += $server.StandardError.BaseStream.CopyToAsync($logs[1])
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    $ready = $false
    while ([DateTime]::UtcNow -lt $deadline) {
        $server.Refresh()
        if ($server.HasExited) { throw "Server exited. See $session/server-error.log (check port $Port)." }
        if (Select-String -LiteralPath "$session/server.log" -Pattern '^Listening on ' -Quiet) { $ready=$true; break }
        Start-Sleep -Milliseconds 200
    }
    if (!$ready) { throw "Server readiness timeout. See $session/server.log" }
    Write-Host "Server started on 127.0.0.1:$Port. Server measurements: $metrics"
    & "$PSScriptRoot/pipeline.ps1" -Scenarios $scenarioPath -Port $Port -Repeat $Repeat -ServerMetrics $metrics -TickRate 30
    $testExit = $LASTEXITCODE
} finally {
    try {
        if ($started) {
            $server.StandardInput.Close()
            if (!$server.WaitForExit(15000)) {
                Write-Warning 'Server did not finish shutdown in 15 seconds. Terminating the test server.'
                $testExit = 1
                $server.Kill()
                if (!$server.WaitForExit(5000)) { throw "Test server process $($server.Id) did not exit." }
            }
            if ($server.ExitCode -ne 0) { $testExit = 1 }
            foreach ($copy in $copies) { $copy.GetAwaiter().GetResult() | Out-Null }
        }
    } finally {
        foreach ($log in $logs) { $log.Dispose() }
        $server.Dispose()
        Write-Host "Server logs retained: $session"
    }
}
exit $testExit
