# Run local bots against a disposable EC2 game server on Windows PowerShell 5.1 or PowerShell 7.
[CmdletBinding()]
param(
    [Alias('Scenario')][string[]]$Scenarios,
    [ValidateRange(1,100)][int]$Repeat = 1,
    [string]$Config,
    [ValidateNotNullOrEmpty()][string]$ProfileName,
    [ValidatePattern('^[a-z]{2}(-[a-z]+)+-\d+$')][string]$Region,
    [switch]$Sso,
    [switch]$KeepStack
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/tools/TestEnvironment.ps1"
. "$PSScriptRoot/tools/AwsTestCli.ps1"
. "$PSScriptRoot/tools/AwsTestIdentity.ps1"

Assert-TestEnvironment -DotNet -LocalRuntime -Drawing -Git -Tar
if (!$Scenarios) { $Scenarios = @(Join-Path $PSScriptRoot 'scenarios/smoke.json') }
$scenarioPaths = @($Scenarios | ForEach-Object { (Resolve-Path -LiteralPath $_ -ErrorAction Stop).ProviderPath })

$defaultConfig = Join-Path $PSScriptRoot 'infra/ec2/config.json'
$hasExplicitConfig = $PSBoundParameters.ContainsKey('Config')
if (!$Config) { $Config = $defaultConfig }
$configPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Config)
$usesDefaultConfig = $configPath -eq [IO.Path]::GetFullPath($defaultConfig)
if ($usesDefaultConfig -and ![IO.File]::Exists($configPath)) {
    $seed = "$configPath.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::Copy((Join-Path $PSScriptRoot 'infra/ec2/config.example.json'), $seed)
        try { [IO.File]::Move($seed, $configPath) }
        catch [IO.IOException] { if (![IO.File]::Exists($configPath)) { throw } }
    } finally { if ([IO.File]::Exists($seed)) { [IO.File]::Delete($seed) } }
}
$baseJson = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8
$settings = $baseJson | ConvertFrom-Json
if ($settings.stackName -notmatch '^[a-zA-Z][a-zA-Z0-9-]{0,100}$') { throw "Invalid stackName in $configPath." }
if ($Region) { $settings.region = $Region }
if (!$settings.PSObject.Properties['profile']) { $settings | Add-Member -NotePropertyName profile -NotePropertyValue '' }
$hasEnvironmentProfile = $env:AWS_PROFILE -or $env:AWS_DEFAULT_PROFILE
$useProjectProfile = !$hasExplicitConfig -and !$ProfileName -and !$hasEnvironmentProfile
if ($ProfileName) {
    $settings.profile = $ProfileName
} elseif ($hasEnvironmentProfile -and !$hasExplicitConfig) {
    $settings.profile = ''
}

# Give every invocation its own stack, including runs kept for further tests.
$suffix = [Guid]::NewGuid().ToString('N').Substring(0,12)
$runId = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + $suffix
$prefixLength = [Math]::Min($settings.stackName.Length, 100 - $suffix.Length)
$settings.stackName = $settings.stackName.Substring(0, $prefixLength) + '-' + $suffix
$runDirectory = Join-Path $PSScriptRoot ".local/ec2/runs/$runId"
$null = New-Item -Path $runDirectory -ItemType Directory -Force
$runConfig = Join-Path $runDirectory 'config.json'
$settings | ConvertTo-Json -Depth 10 | Write-Utf8File $runConfig
& "$PSScriptRoot/infra.ps1" validate -Config $runConfig

Ensure-AwsTestCli
$identityArgs = @{Region=$settings.region; ProfileName=$settings.profile}
if ($Sso) {
    $identityArgs.Sso = $true
    $identityArgs.AllowSsoProfileSwitch = $useProjectProfile
}
$effectiveProfile = Connect-AwsTestIdentity @identityArgs
if ($useProjectProfile -and $effectiveProfile -and $settings.profile -cne $effectiveProfile) {
    # Remember the first interactive login without persisting per-run region or stack overrides.
    $base = $baseJson | ConvertFrom-Json
    $base | Add-Member -Force -NotePropertyName profile -NotePropertyValue $effectiveProfile
    $saved = "$configPath.$suffix.tmp"
    try {
        $base | ConvertTo-Json -Depth 10 | Write-Utf8File $saved
        if ((Get-Content -LiteralPath $configPath -Raw -Encoding UTF8) -ceq $baseJson) {
            [IO.File]::Replace($saved, $configPath, [NullString]::Value)
        }
    } finally { if ([IO.File]::Exists($saved)) { [IO.File]::Delete($saved) } }
}
$settings.profile = [string]$effectiveProfile
$settings | ConvertTo-Json -Depth 10 | Write-Utf8File $runConfig
$quotedConfig = "'" + $runConfig.Replace("'", "''") + "'"
Write-Host "AWS test stack: $($settings.stackName) ($($settings.region), $($settings.instanceType)). AWS usage charges may apply."
Write-Host "Run configuration: $runConfig"
Write-Host "To remove this stack manually: ./infra.ps1 down -Config $quotedConfig"
if ($KeepStack) { Write-Host 'The stack will remain available after the test (-KeepStack).' }

& "$PSScriptRoot/pipeline.ps1" -Target ec2 -Provision -Cleanup:(!$KeepStack) -Config $runConfig -Scenarios $scenarioPaths -Repeat $Repeat
exit $LASTEXITCODE
