# Run in either supported shell. Every CLI call is replaced by this in-memory fixture.
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'tools/AwsTestIdentity.ps1')
$nativeBrowserSignIn = (Get-Command Invoke-AwsBrowserSignIn).ScriptBlock

function Ensure-AwsTestCli([version]$MinimumVersion) {
    if ($MinimumVersion -ne [version]'2.32.0') { throw 'Console login requires AWS CLI 2.32.0.' }
    $script:cliChecks++
}

function aws {
    $call = @($args)
    $nameIndex = [Array]::IndexOf($call, '--profile')
    $cliProfile = if ($nameIndex -ge 0) { $call[$nameIndex + 1] } else { '<ambient>' }
    $global:LASTEXITCODE = 0
    switch ($call[0]) {
        'sts' {
            $script:probes.Add($cliProfile)
            if ($call[1] -cne 'get-caller-identity' -or $call -notcontains 'Account' -or $call -notcontains 'ap-northeast-2') { throw 'Unexpected account lookup.' }
            if ($logins.Count -eq 0) { $message = $firstFailure } else { $message = $afterLoginFailure }
            if ($message) { $global:LASTEXITCODE = 255; Write-Error $message; return }
            return '123456789012'
        }
        'configure' {
            if ($call[1] -eq 'list-profiles') { return $profileNames }
            if ($call[1] -ne 'get') { throw 'Unexpected profile lookup.' }
            if ($call[2] -eq 'source_profile' -and $profileSources.ContainsKey($cliProfile)) { return $profileSources[$cliProfile] }
            if ($call[2] -eq 'sso_session' -and $ssoProfiles -contains $cliProfile) { return 'company' }
            if ($call[2] -eq 'sso_start_url' -and $legacyProfiles -contains $cliProfile) { return 'https://example.invalid/start' }
            if ($call[2] -notin @('source_profile','sso_session','sso_start_url')) { throw 'Unexpected config field.' }
            $global:LASTEXITCODE = 1
            return
        }
        default { throw 'Unexpected AWS query.' }
    }
}

function Invoke-AwsBrowserSignIn([string[]]$Arguments) {
    $nameIndex = [Array]::IndexOf($Arguments, '--profile')
    $unknownFlags = @($Arguments | Where-Object { $_ -like '--*' -and $_ -notin @('--profile','--region','--no-cli-pager') })
    if ($nameIndex -lt 0 -or $unknownFlags.Count) { throw "Unexpected sign-in flags: $unknownFlags" }
    $kind = $Arguments[0]
    if ($kind -eq 'configure' -and $Arguments[1] -eq 'sso') { $kind = 'wizard' }
    elseif ($kind -notin @('login','sso') -or $Arguments -notcontains 'ap-northeast-2') { throw 'Unexpected sign-in action.' }
    $script:logins.Add("$kind/$($Arguments[$nameIndex + 1])")
    return $loginExit
}

function Test-IdentityCase {
    param(
        [string]$Label, [string]$FirstFailure, [string]$ProfileName, [string]$ExpectedProfile,
        [string]$ExpectedLogin, [string[]]$ProfileNames, [hashtable]$ProfileSources=@{},
        [string]$AfterLoginFailure, [int]$LoginExit, [string]$ExpectedError,
        [switch]$Sso, [switch]$AllowSsoProfileSwitch, [string[]]$SsoProfiles, [string[]]$LegacyProfiles,
        [string]$ExpectedFirstProbe, [int]$ExpectedProbeCount = -1
    )
    $script:probes = [System.Collections.Generic.List[string]]::new()
    $script:logins = [System.Collections.Generic.List[string]]::new()
    $script:cliChecks = 0
    $message = ''
    $result = $null
    try { $result = Connect-AwsTestIdentity -Region ap-northeast-2 -ProfileName $ProfileName -Sso:$Sso -AllowSsoProfileSwitch:$AllowSsoProfileSwitch }
    catch { $message = $_.Exception.Message }

    if ($ExpectedError) {
        if ($message -notlike "*$ExpectedError*" -or $message -match 'private-fixture-value') { throw "Wrong diagnostic in ${Label}: $message" }
    } elseif ($message -or [string]$result -cne $ExpectedProfile) {
        throw "Unexpected result in ${Label}: '$result', '$message'."
    }
    if (($logins -join ',') -cne $ExpectedLogin) { throw "Wrong interactive flow in ${Label}: $logins." }
    if ($cliChecks -ne [int]($ExpectedLogin -like 'login/*')) { throw "Wrong CLI upgrade behavior in $Label." }
    if ($ExpectedProbeCount -ge 0) {
        if ($probes.Count -ne $ExpectedProbeCount -or ($ExpectedProbeCount -and $probes[0] -cne $ExpectedFirstProbe)) { throw "Wrong SSO identity probes in ${Label}: $probes" }
        return
    }
    $firstProfile = if ($ProfileName) { $ProfileName } else { '<ambient>' }
    if ($probes[0] -cne $firstProfile) { throw "Wrong initial identity in $Label." }
    $verifyAfterLogin = $ExpectedLogin -and ($LoginExit -eq 0 -or ($LoginExit -eq 255 -and $ExpectedLogin -like 'login/*'))
    if ($verifyAfterLogin) {
        $verifiedProfile = if ($ProfileName) { $ProfileName } else { $ExpectedLogin.Substring($ExpectedLogin.IndexOf('/') + 1) }
        if ($probes.Count -ne 2 -or $probes[1] -cne $verifiedProfile) { throw "Missing final STS verification for '$verifiedProfile' in $Label." }
    } elseif ($probes.Count -ne 1) { throw "Unexpected extra identity probe in $Label." }
}

$savedProfile = $env:AWS_PROFILE
$savedDefaultProfile = $env:AWS_DEFAULT_PROFILE
try {
    $env:AWS_PROFILE = $null
    $env:AWS_DEFAULT_PROFILE = $null
    $missing = 'Unable to locate credentials. You can configure credentials by running "aws login".'
    $expiredSso = 'The SSO session associated with this profile has expired or is otherwise invalid.'
    $expiredConsole = "Your session has expired or credentials have changed. Please reauthenticate using 'aws login'."
    Test-IdentityCase 'environment credentials'
    Test-IdentityCase 'explicit profile' -ProfileName dev -ExpectedProfile dev
    Test-IdentityCase 'saved personal login on retry' -ProfileName deathwish-test -ExpectedProfile deathwish-test
    Test-IdentityCase 'first use' -FirstFailure $missing -ExpectedLogin 'login/deathwish-test' -ExpectedProfile deathwish-test
    Test-IdentityCase 'optional post-login setup failed after successful sign-in' -FirstFailure $missing -ExpectedLogin 'login/deathwish-test' -LoginExit 255 -ExpectedProfile deathwish-test
    Test-IdentityCase 'post-login recovery verifies selected role' -ProfileName deploy -ProfileSources @{deploy='personal'} -FirstFailure $expiredConsole -ExpectedLogin 'login/personal' -LoginExit 255 -ExpectedProfile deploy
    Test-IdentityCase 'exit 255 with unusable credentials' -ProfileName studio -FirstFailure $expiredConsole -ExpectedLogin 'login/studio' -LoginExit 255 -AfterLoginFailure 'private-fixture-value' -ExpectedError '255'
    Test-IdentityCase 'other personal login failure' -FirstFailure $missing -ExpectedLogin 'login/deathwish-test' -LoginExit 42 -ExpectedError '42'
    Test-IdentityCase 'occupied name' -FirstFailure $missing -ProfileNames 'deathwish-test','deathwish-test-2' -ExpectedLogin 'login/deathwish-test-3' -ExpectedProfile deathwish-test-3
    Test-IdentityCase 'missing named profile' -FirstFailure 'The config profile (sandbox) could not be found' -ProfileName sandbox -ExpectedLogin 'login/sandbox' -ExpectedProfile sandbox
    Test-IdentityCase 'expired default SSO' -FirstFailure $expiredSso -ExpectedLogin 'sso/default' -ExpectedProfile default
    Test-IdentityCase 'SSO cache missing' -FirstFailure 'Error loading SSO Token: Token for staff does not exist' -ProfileName staff -ExpectedLogin 'sso/staff' -ExpectedProfile staff
    Test-IdentityCase 'role using SSO' -FirstFailure $expiredSso -ProfileSources @{ deploy='staff' } -ProfileName deploy -ExpectedLogin 'sso/staff' -ExpectedProfile deploy
    Test-IdentityCase 'expired console' -FirstFailure $expiredConsole -ProfileName personal -ExpectedLogin 'login/personal' -ExpectedProfile personal
    Test-IdentityCase 'network' -FirstFailure 'Could not connect to the endpoint URL' -ExpectedError 'network'
    Test-IdentityCase 'permissions' -FirstFailure 'An error occurred (AccessDenied)' -ExpectedError 'permissions'
    Test-IdentityCase 'expired external keys' -FirstFailure '(ExpiredToken)' -ExpectedError 'credential provider'
    Test-IdentityCase 'provider diagnostic' -FirstFailure 'Issue in credential_process: private-fixture-value' -ExpectedError 'credential provider'
    Test-IdentityCase 'unknown diagnostic' -FirstFailure 'private-fixture-value' -ExpectedError 'identity check failed'
    Test-IdentityCase 'browser cancelled' -FirstFailure $missing -ExpectedLogin 'login/deathwish-test' -LoginExit 130 -ExpectedError 'did not complete'
    Test-IdentityCase 'post-login rejection' -FirstFailure $missing -ExpectedLogin 'login/deathwish-test' -AfterLoginFailure 'AccessDenied' -ExpectedError 'could not verify'
    Test-IdentityCase 'new organization' -Sso -ExpectedLogin 'wizard/deathwish-test' -ExpectedProfile deathwish-test -ExpectedFirstProbe deathwish-test -ExpectedProbeCount 1
    Test-IdentityCase 'named new organization' -Sso -ProfileName studio -ExpectedLogin 'wizard/studio' -ExpectedProfile studio -ExpectedFirstProbe studio -ExpectedProbeCount 1
    Test-IdentityCase 'valid default SSO over environment keys' -Sso -ProfileNames default -SsoProfiles default -ExpectedProfile default -ExpectedFirstProbe default -ExpectedProbeCount 1
    Test-IdentityCase 'legacy SSO profile' -Sso -ProfileName studio -ProfileNames studio -LegacyProfiles studio -ExpectedProfile studio
    Test-IdentityCase 'expired named SSO' -Sso -ProfileName studio -ProfileNames studio -SsoProfiles studio -FirstFailure $expiredSso -ExpectedLogin 'sso/studio' -ExpectedProfile studio
    Test-IdentityCase 'SSO exit 255' -Sso -ProfileName studio -ProfileNames studio -SsoProfiles studio -FirstFailure $expiredSso -ExpectedLogin 'sso/studio' -LoginExit 255 -ExpectedError '255'
    Test-IdentityCase 'SSO wizard exit 255' -Sso -ExpectedLogin 'wizard/deathwish-test' -LoginExit 255 -ExpectedError '255' -ExpectedProbeCount 0
    Test-IdentityCase 'explicit provider mismatch' -Sso -ProfileName existing -ProfileNames existing -ExpectedError 'different credential provider' -ExpectedProbeCount 0
    Test-IdentityCase 'switch generated personal settings to SSO' -Sso -AllowSsoProfileSwitch -ProfileName deathwish-test -ProfileNames deathwish-test -ExpectedLogin 'wizard/deathwish-test-2' -ExpectedProfile deathwish-test-2 -ExpectedFirstProbe deathwish-test-2 -ExpectedProbeCount 1
    Test-IdentityCase 'cancel organization setup' -Sso -ExpectedLogin 'wizard/deathwish-test' -LoginExit 130 -ExpectedError 'did not complete' -ExpectedProbeCount 0
    $env:AWS_PROFILE = 'organization'
    Test-IdentityCase 'ambient named SSO' -FirstFailure $expiredSso -ExpectedLogin 'sso/organization' -ExpectedProfile organization
    Write-Host 'PASS AWS identity selection, browser login, SSO renewal, cancellation, and failure safeguards.'
} finally {
    $env:AWS_PROFILE = $savedProfile
    $env:AWS_DEFAULT_PROFILE = $savedDefaultProfile
}

# Exercise the real process boundary without opening a browser or using an AWS account.
$fixturePath = Join-Path ([IO.Path]::GetTempPath()) ('deathwish-login-' + [Guid]::NewGuid().ToString('N'))
$previousPath = $env:PATH
$previousToolkitHint = $env:AWS_CLI_AGENT_TOOLKIT_HINT_DISABLED
$null = New-Item -ItemType Directory -Path $fixturePath
try {
    $source = @'
using System;
class FakeAws {
    static int Main(string[] args) {
        if (Environment.GetEnvironmentVariable("AWS_CLI_AGENT_TOOLKIT_HINT_DISABLED") != "true") return 41;
        if (args.Length == 1 && args[0] == "cancel") return 37;
        return args.Length == 5 && args[0] == "profile name" && args[1] == "quote\"inside"
            && args[2] == "trailing\\" && args[3] == Console.IsInputRedirected.ToString()
            && args[4] == Console.IsOutputRedirected.ToString() ? 0 : 9;
    }
}
'@
    $codePath = Join-Path $fixturePath 'fake.cs'
    $exePath = Join-Path $fixturePath 'aws.exe'
    [IO.File]::WriteAllText($codePath, $source)
    $compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
    if (!(Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe' }
    & $compiler /nologo /target:exe "/out:$exePath" $codePath
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile interactive console fixture.' }
    $env:PATH = "$fixturePath;$previousPath"
    $env:AWS_CLI_AGENT_TOOLKIT_HINT_DISABLED = 'false'
    $resolvedAws = (Get-Command aws -CommandType Application | Select-Object -First 1).Source
    if ($resolvedAws -cne $exePath) { throw 'Fixture executable did not resolve first on PATH.' }
    $successExit = & $nativeBrowserSignIn @('profile name','quote"inside','trailing\',[Console]::IsInputRedirected.ToString(),[Console]::IsOutputRedirected.ToString())
    $cancelExit = & $nativeBrowserSignIn @('cancel')
    if ($successExit -isnot [int] -or $successExit -ne 0 -or $cancelExit -isnot [int] -or $cancelExit -ne 37) {
        throw "Native sign-in exit code was lost (success '$successExit', cancel '$cancelExit')."
    }
    if ($env:AWS_CLI_AGENT_TOOLKIT_HINT_DISABLED -cne 'false') { throw 'Sign-in changed the caller toolkit preference.' }
    Write-Host 'PASS native sign-in console handles, quoted arguments, subprocess-only toolkit suppression and exit codes.'
} finally {
    $env:PATH = $previousPath
    $env:AWS_CLI_AGENT_TOOLKIT_HINT_DISABLED = $previousToolkitHint
    foreach ($name in @('fake.cs','aws.exe')) {
        $path = Join-Path $fixturePath $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
    [IO.Directory]::Delete($fixturePath)
}
