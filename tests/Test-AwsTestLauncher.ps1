# Exercises the Windows launcher with an isolated project and simulated AWS sign-in and deployment.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. "$repo/tools/TestEnvironment.ps1"

function Read-TestJson([string]$Path) {
    return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Assert-Result([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

$results = Join-Path $repo 'test-results'
$fixture = Join-Path $results ('aws launcher ' + [Guid]::NewGuid().ToString('N'))
foreach ($directory in @('tools','infra/ec2','scenarios')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $fixture $directory) | Out-Null
}
Copy-Item -LiteralPath "$repo/start-aws-test.ps1" -Destination $fixture
Copy-Item -LiteralPath "$repo/tools/TestEnvironment.ps1" -Destination "$fixture/tools"
Copy-Item -LiteralPath "$repo/infra/ec2/config.example.json" -Destination "$fixture/infra/ec2"
Copy-Item -LiteralPath "$repo/scenarios/smoke.json" -Destination "$fixture/scenarios"
Copy-Item -LiteralPath "$repo/scenarios/movement.json" -Destination "$fixture/scenarios/custom scenario.json"

$cli = {
    function Ensure-AwsTestCli {
        param([version]$MinimumVersion)
        Add-Content -LiteralPath "$PSScriptRoot/../calls.txt" -Value 'cli'
    }
}
$identity = {
    function Connect-AwsTestIdentity {
        param([string]$Region, [string]$ProfileName, [switch]$Sso, [switch]$AllowSsoProfileSwitch)
        $fixtureRoot = Split-Path $PSScriptRoot -Parent
        Add-Content -LiteralPath "$fixtureRoot/calls.txt" -Value 'identity'
        @{
            region=$Region; profile=$ProfileName; sso=$Sso.IsPresent
            allowProfileSwitch=$AllowSsoProfileSwitch.IsPresent
        } | ConvertTo-Json | Write-Utf8File "$fixtureRoot/auth-request.json"
        $response = Get-Content -LiteralPath "$fixtureRoot/auth-response.txt" -Encoding UTF8
        if ($response -eq 'cancel') { throw 'The simulated browser login was cancelled.' }
        if ($Sso -and $AllowSsoProfileSwitch) { return 'deathwish-sso' }
        if ($Sso -and !$ProfileName -and $env:AWS_DEFAULT_PROFILE) { return $env:AWS_DEFAULT_PROFILE }
        if ($Sso -and !$ProfileName -and $env:AWS_PROFILE) { return $env:AWS_PROFILE }
        if ($ProfileName) { return $ProfileName }
        if ($response -eq 'login') { return 'deathwish-test' }
    }
}
$pipeline = {
    param($Target, [switch]$Provision, [switch]$Cleanup, [string[]]$Scenarios, [int]$Repeat, [string]$Config)
    Add-Content -LiteralPath "$PSScriptRoot/calls.txt" -Value 'pipeline'
    @{
        target=$Target
        provision=$Provision.IsPresent
        cleanup=$Cleanup.IsPresent
        scenarios=@($Scenarios)
        repeat=$Repeat
        config=(Resolve-Path -LiteralPath $Config).Path
    } | ConvertTo-Json | Write-Utf8File "$PSScriptRoot/pipeline-call.json"
    exit [int](Get-Content -LiteralPath "$PSScriptRoot/pipeline-exit.txt" -Encoding UTF8)
}
$infra = {
    param($Action, $Config)
    if ($Action -ne 'validate') { throw "Unexpected infra action: $Action" }
}
$cli.ToString() | Write-Utf8File "$fixture/tools/AwsTestCli.ps1"
$identity.ToString() | Write-Utf8File "$fixture/tools/AwsTestIdentity.ps1"
$pipeline.ToString() | Write-Utf8File "$fixture/pipeline.ps1"
$infra.ToString() | Write-Utf8File "$fixture/infra.ps1"
'login' | Write-Utf8File "$fixture/auth-response.txt"
'0' | Write-Utf8File "$fixture/pipeline-exit.txt"

$launcher = Join-Path $fixture 'start-aws-test.ps1'
$defaultConfig = Join-Path $fixture 'infra/ec2/config.json'
$smoke = (Resolve-Path -LiteralPath "$fixture/scenarios/smoke.json").Path
$custom = (Resolve-Path -LiteralPath "$fixture/scenarios/custom scenario.json").Path
$awsProfile = $env:AWS_PROFILE
$defaultProfile = $env:AWS_DEFAULT_PROFILE
try {
    $env:AWS_PROFILE = $null
    $env:AWS_DEFAULT_PROFILE = $null
    & $launcher
    Assert-Result ($LASTEXITCODE -eq 0) 'Default smoke test did not return success.'
    $first = Read-TestJson "$fixture/pipeline-call.json"
    $firstRequest = Read-TestJson "$fixture/auth-request.json"
    $base = Read-TestJson $defaultConfig
    Assert-Result (!$firstRequest.profile -and $firstRequest.region -eq 'ap-northeast-2') 'First sign-in should use the ambient credential chain in Seoul.'
    Assert-Result (!$firstRequest.sso -and !$firstRequest.allowProfileSwitch) 'Implicit sign-in should not force SSO or request a profile switch.'
    Assert-Result (($first.target -eq 'ec2') -and $first.provision -and $first.cleanup) 'Default test must provision EC2 and request cleanup.'
    Assert-Result ($first.repeat -eq 1 -and $first.scenarios.Count -eq 1 -and $first.scenarios[0] -eq $smoke) 'Default scenario must be one smoke run.'
    Assert-Result ($base.profile -eq 'deathwish-test') 'Generated test config did not remember the new browser profile.'
    $runSettings = Read-TestJson $first.config
    Assert-Result ($runSettings.profile -eq $base.profile -and $runSettings.region -eq $base.region) 'Recovery config did not record the selected identity and region.'
    $runsRoot = [IO.Path]::GetFullPath((Join-Path $fixture '.local/ec2/runs'))
    $runDirectory = Split-Path $first.config -Parent
    Assert-Result ((Split-Path $runDirectory -Parent) -eq $runsRoot -and (Split-Path $first.config -Leaf) -eq 'config.json') 'Recovery config was not written to this run directory.'
    Assert-Result ($runSettings.stackName.StartsWith($base.stackName + '-') -and $runSettings.stackName -ne $base.stackName) 'Default stack was not isolated from the base name.'
    Assert-Result (((Get-Content -LiteralPath "$fixture/calls.txt") -join ',') -eq 'cli,identity,pipeline') 'Bootstrap stages were skipped or out of order.'

    & $launcher
    $second = Read-TestJson "$fixture/pipeline-call.json"
    $secondSettings = Read-TestJson $second.config
    Assert-Result ((Read-TestJson "$fixture/auth-request.json").profile -eq $base.profile) 'Next run did not use the saved AWS profile.'
    Assert-Result ($first.config -ne $second.config -and $runSettings.stackName -ne $secondSettings.stackName) 'Two smoke tests would share a recoverable stack.'

    & $launcher -Sso
    $ssoRequest = Read-TestJson "$fixture/auth-request.json"
    $ssoRun = Read-TestJson "$fixture/pipeline-call.json"
    Assert-Result ($ssoRequest.sso -and $ssoRequest.allowProfileSwitch -and $ssoRequest.profile -eq $base.profile) 'Implicit saved personal profile could not switch to an SSO profile.'
    Assert-Result ((Read-TestJson $defaultConfig).profile -eq 'deathwish-sso' -and (Read-TestJson $ssoRun.config).profile -eq 'deathwish-sso') 'Selected SSO profile must be available to future runs and stack recovery.'
    $savedHash = (Get-FileHash -LiteralPath $defaultConfig).Hash
    & $launcher -Sso -ProfileName 'org-sso'
    $ssoOverride = Read-TestJson "$fixture/auth-request.json"
    $explicitRun = Read-TestJson "$fixture/pipeline-call.json"
    Assert-Result ($ssoOverride.sso -and !$ssoOverride.allowProfileSwitch -and $ssoOverride.profile -eq 'org-sso') 'Explicit profile must be used for SSO as given.'
    Assert-Result ((Read-TestJson $explicitRun.config).profile -eq 'org-sso' -and (Get-FileHash -LiteralPath $defaultConfig).Hash -eq $savedHash) 'Explicit SSO profile should only affect the current run.'
    & $launcher -Sso -Config $defaultConfig
    $explicitDefault = Read-TestJson "$fixture/auth-request.json"
    Assert-Result ($explicitDefault.sso -and !$explicitDefault.allowProfileSwitch -and $explicitDefault.profile -eq 'deathwish-sso') 'An explicit config at the default path must be respected.'

    $alternate = Join-Path $fixture 'my test config.json'
    $base.roomCount = 7
    $base.stackName = 'fixture-server'
    $base | ConvertTo-Json | Write-Utf8File $alternate
    $originalHash = (Get-FileHash -LiteralPath $alternate).Hash
    & $launcher -Config $alternate -Sso
    $customSso = Read-TestJson "$fixture/auth-request.json"
    Assert-Result ($customSso.sso -and !$customSso.allowProfileSwitch -and $customSso.profile -eq $base.profile) 'A custom config must retain its explicitly configured identity.'
    '23' | Write-Utf8File "$fixture/pipeline-exit.txt"
    & $launcher -Config $alternate -ProfileName 'team-test' -Region 'us-west-2' -Repeat 3 -KeepStack -Scenarios $custom,$smoke
    Assert-Result ($LASTEXITCODE -eq 23) 'Launcher lost the test pipeline exit status.'
    $overrides = Read-TestJson "$fixture/pipeline-call.json"
    $overrideRequest = Read-TestJson "$fixture/auth-request.json"
    $settings = Read-TestJson $overrides.config
    Assert-Result ($overrides.provision -and !$overrides.cleanup -and $overrides.repeat -eq 3) 'KeepStack or Repeat was lost.'
    Assert-Result ($overrides.scenarios.Count -eq 2 -and $overrides.scenarios[0] -eq $custom -and $overrides.scenarios[1] -eq $smoke) 'Scenario order or a path with spaces was lost.'
    Assert-Result ($overrideRequest.region -eq 'us-west-2' -and $overrideRequest.profile -eq 'team-test') 'AWS sign-in did not use the explicit region and profile.'
    Assert-Result ($settings.region -eq 'us-west-2' -and $settings.profile -eq 'team-test' -and $settings.roomCount -eq 7 -and $settings.stackName.StartsWith('fixture-server-')) 'Run config lost overrides or user EC2 settings.'
    Assert-Result ((Get-FileHash -LiteralPath $alternate).Hash -eq $originalHash) 'One-run overrides changed the user config.'

    $base.profile = ''
    $base | ConvertTo-Json | Write-Utf8File $alternate
    'ambient' | Write-Utf8File "$fixture/auth-response.txt"
    '0' | Write-Utf8File "$fixture/pipeline-exit.txt"
    & $launcher -Config $alternate
    $ambient = Read-TestJson "$fixture/pipeline-call.json"
    Assert-Result (!((Read-TestJson $ambient.config).profile)) 'Valid ambient credentials were replaced with a named AWS profile.'

    foreach ($variable in @('AWS_PROFILE','AWS_DEFAULT_PROFILE')) {
        [Environment]::SetEnvironmentVariable($variable, 'team-environment', 'Process')
        & $launcher -Sso
        $environmentRequest = Read-TestJson "$fixture/auth-request.json"
        $environmentRun = Read-TestJson "$fixture/pipeline-call.json"
        Assert-Result ($environmentRequest.sso -and !$environmentRequest.profile -and !$environmentRequest.allowProfileSwitch) "$variable should select the ambient provider over the remembered profile."
        Assert-Result ((Read-TestJson $environmentRun.config).profile -eq 'team-environment' -and (Get-FileHash -LiteralPath $defaultConfig).Hash -eq $savedHash) "$variable was not used for just this run."
        [Environment]::SetEnvironmentVariable($variable, $null, 'Process')
    }

    'cancel' | Write-Utf8File "$fixture/auth-response.txt"
    [IO.File]::WriteAllText("$fixture/calls.txt", '')
    $failed = $false
    try {
        & $launcher -Config $alternate
        $failed = $LASTEXITCODE -ne 0
    } catch { $failed = $true }
    $calls = Get-Content -LiteralPath "$fixture/calls.txt"
    Assert-Result ($failed -and ($calls -contains 'identity') -and ($calls -notcontains 'pipeline')) 'Cancelled sign-in should stop before provisioning.'
} finally {
    $env:AWS_PROFILE = $awsProfile
    $env:AWS_DEFAULT_PROFILE = $defaultProfile
}
Write-Host 'PASS one-command EC2 smoke, browser and SSO profiles, run isolation, recovery config, overrides, retention, cancellation and exit status.'
