# Compatible with Windows PowerShell 5.1 and PowerShell 7.
[CmdletBinding()]
param(
    [string]$Scenario,
    [ValidateSet('local','ec2')][string]$Target = 'local',
    [string]$ServerHost = '127.0.0.1',
    [ValidateRange(1,65535)][int]$Port = 7777,
    [string]$OutputDirectory,
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/tools/TestEnvironment.ps1"
Assert-TestEnvironment -DotNet -LocalRuntime
if (!$Scenario) { $Scenario = Join-Path $PSScriptRoot 'scenarios/movement.json' }
$scenarioPath = (Resolve-Path -LiteralPath $Scenario).Path
$project = Join-Path $PSScriptRoot 'mockclient/DeathWish.LoadTest'
& dotnet build $project -c Release --nologo -m:1 -nr:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Load test build failed.' }
$dll = Join-Path $project 'bin/Release/net10.0/DeathWish.LoadTest.dll'
if ($ValidateOnly) {
    & dotnet $dll $scenarioPath --validate
    exit $LASTEXITCODE
}
if ($Target -eq 'ec2') {
    if ($PSBoundParameters.ContainsKey('ServerHost') -or $PSBoundParameters.ContainsKey('Port')) {
        throw 'For explicit host/port omit -Target ec2.'
    }
    $endpointPath = Join-Path $PSScriptRoot '.local/ec2/endpoint.json'
    if (!(Test-Path -LiteralPath $endpointPath)) { throw 'Run ./infra.ps1 up or status first.' }
    $endpoint = Get-Content -Encoding UTF8 -LiteralPath $endpointPath -Raw | ConvertFrom-Json
    $ServerHost = $endpoint.host
    $Port = $endpoint.port
}
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $PSScriptRoot ('test-results/' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
}
& dotnet $dll $scenarioPath $ServerHost $Port $OutputDirectory
exit $LASTEXITCODE
