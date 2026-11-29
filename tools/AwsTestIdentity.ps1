# Keep native diagnostics private during discovery. A credential_process can write arbitrary text to stderr.
function Invoke-AwsIdentityQuery([string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    $lines = @(& aws @Arguments 2>&1)
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Text = ($lines -join "`n").Trim() }
}

function Get-AwsTestAccount([string]$Region, [string]$ProfileName) {
    $arguments = @('sts', 'get-caller-identity', '--region', $Region, '--query', 'Account', '--output', 'text', '--no-cli-pager')
    if ($ProfileName) { $arguments += @('--profile', $ProfileName) }
    $result = Invoke-AwsIdentityQuery $arguments
    if ($result.ExitCode -eq 0) {
        if ($result.Text -notmatch '(?m)^([0-9]{12})\s*$') { throw 'STS returned an unexpected account ID.' }
        Write-Host "Verified AWS account $($Matches[1]) in $Region."
    }
    return $result
}

function Get-AwsLoginSetting([string]$Key, [string]$ProfileName) {
    $result = Invoke-AwsIdentityQuery @('configure', 'get', $Key, '--profile', $ProfileName)
    if ($result.ExitCode -eq 1 -and !$result.Text) { return }
    if ($result.ExitCode -ne 0 -or !$result.Text) { throw 'AWS CLI could not read the selected profile configuration.' }
    return $result.Text
}

function Get-AwsLoginSourceProfile([string]$ProfileName) {
    $visited = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    while ($visited.Add($ProfileName)) {
        $source = Get-AwsLoginSetting 'source_profile' $ProfileName
        if (!$source) { return $ProfileName }
        $ProfileName = $source
    }
    throw 'AWS profile source_profile contains a cycle.'
}

function Get-AwsTestProfileNames {
    $profiles = Invoke-AwsIdentityQuery @('configure', 'list-profiles', '--no-cli-pager')
    if ($profiles.ExitCode -ne 0) { throw 'Could not list local AWS profiles before browser sign-in.' }
    return ($profiles.Text -split '\r?\n')
}

function New-AwsTestProfileName([string[]]$ExistingNames) {
    $name = 'deathwish-test'
    for ($suffix = 2; $ExistingNames -contains $name; $suffix++) { $name = "deathwish-test-$suffix" }
    return $name
}

function Invoke-AwsBrowserSignIn([string[]]$Arguments) {
    # Inherit the original console handles so the SSO wizard can display prompts without trailing newlines.
    $executable = (Get-Command aws -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    # .NET Framework accepts one command line. Escape embedded quotes and terminal backslashes for argv.
    $quoted = foreach ($argument in $Arguments) {
        '"' + (($argument -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
    }
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $executable
    $start.Arguments = $quoted -join ' '
    $start.UseShellExecute = $false
    # The optional agent setup runs after authentication. The EC2 test only needs AWS credentials.
    $start.EnvironmentVariables['AWS_CLI_AGENT_TOOLKIT_HINT_DISABLED'] = 'true'
    $process = [Diagnostics.Process]::Start($start)
    try {
        # Only wait for the CLI. A browser opened by it can outlive the login command.
        $process.WaitForExit()
        return $process.ExitCode
    } finally { $process.Dispose() }
}

function Confirm-AwsLogin([string]$Region, [string]$ProfileName, [int]$LoginExitCode, [switch]$ConsoleLogin) {
    # A first-time console login may save the profile and then fail during optional CLI setup.
    $checkAfterError = $ConsoleLogin -and $LoginExitCode -eq 255
    if ($LoginExitCode -ne 0 -and !$checkAfterError) {
        throw "AWS browser sign-in did not complete (exit $LoginExitCode)."
    }
    $result = Get-AwsTestAccount -Region $Region -ProfileName $ProfileName
    if ($result.ExitCode -ne 0) {
        $quotedName = "'" + $ProfileName.Replace("'", "''") + "'"
        throw "AWS login exited with code $LoginExitCode and STS could not verify profile $quotedName. Check with: aws sts get-caller-identity --profile $quotedName --region $Region"
    }
    if ($checkAfterError) {
        Write-Host "AWS login exited with code 255. STS verified profile '$ProfileName'; continuing with this profile."
    }
    return $ProfileName
}

function Connect-AwsTestIdentity {
    param([Parameter(Mandatory=$true)][string]$Region, [string]$ProfileName, [switch]$Sso, [switch]$AllowSsoProfileSwitch)
    $selected = $ProfileName
    if (!$selected) { $selected = $env:AWS_DEFAULT_PROFILE }
    if (!$selected) { $selected = $env:AWS_PROFILE }

    if ($Sso) {
        $names = @(Get-AwsTestProfileNames)
        $candidate = if ($selected) { $selected } else { 'default' }
        $hasSsoProfile = $false
        if ($names -ccontains $candidate) {
            $source = Get-AwsLoginSourceProfile $candidate
            $hasSsoProfile = (Get-AwsLoginSetting 'sso_session' $source) -or (Get-AwsLoginSetting 'sso_start_url' $source)
            if (!$hasSsoProfile -and $selected -and !$AllowSsoProfileSwitch) {
                throw "Profile '$candidate' already uses a different credential provider. For Identity Center choose a new profile with -ProfileName or select an existing SSO profile."
            }
        }
        if (!$hasSsoProfile) {
            if (!$selected -or $names -ccontains $selected) { $selected = New-AwsTestProfileName $names }
            Write-Host "Configure Identity Center profile '$selected' in this terminal. Enter your organization's portal URL and SSO region, then approve AWS sign-in in the browser."
            $loginExit = Invoke-AwsBrowserSignIn @('configure', 'sso', '--profile', $selected, '--no-cli-pager')
            return (Confirm-AwsLogin $Region $selected $loginExit)
        }
        # Pin the verified SSO profile so environment keys cannot take precedence.
        $selected = $candidate
        $ProfileName = $candidate
    }

    # An explicit --profile bypasses environment credentials. Preserve the default provider chain in automatic mode.
    $probe = Get-AwsTestAccount -Region $Region -ProfileName $ProfileName
    if ($probe.ExitCode -eq 0) { return $ProfileName }
    $reason = $probe.Text
    if ($reason -match 'Could not connect to the endpoint|Failed to connect to proxy|SSL validation failed|Connection was closed|timed out|NameResolutionError') {
        throw "AWS STS could not be reached in $Region. Check your network, proxy and TLS settings."
    }
    if ($reason -match 'AccessDenied|Forbidden|insufficient permissions|UnauthorizedOperation') {
        throw 'AWS denied the credential or STS operation. Check the selected identity and its permissions.'
    }
    if ($reason -match 'custom-process|credential_process|Partial credentials|InvalidClientTokenId|ExpiredToken|InvalidAccessKeyId|SignatureDoesNotMatch') {
        throw 'The selected credential provider returned invalid or expired credentials. Refresh that provider or select a different AWS profile.'
    }

    $isSso = $reason -match 'Error loading SSO Token|SSO session associated with this profile has expired|Error when retrieving token from sso: Token has expired'
    $isConsoleSession = $reason -match 'reauthenticate using [''"]aws login|Error loading login session token'
    $isMissing = $reason -match 'Unable to locate credentials|The config profile \(.+?\) could not be found'
    if (!$isSso -and !$isConsoleSession -and !$isMissing) {
        throw "AWS identity check failed (exit $($probe.ExitCode)). Run aws sts get-caller-identity with your selected profile and region for the original CLI diagnostic."
    }
    if ($Sso -and !$isSso) { throw "Check the IAM Identity Center account and role for profile '$selected'." }

    if ($isMissing -and !$selected) {
        $selected = New-AwsTestProfileName @(Get-AwsTestProfileNames)
    }
    if (!$selected) { $selected = 'default' }

    # Refresh the source session of an assumed role, then verify the original role profile.
    $loginProfile = if ($isMissing) { $selected } else { Get-AwsLoginSourceProfile $selected }
    if ($isSso) {
        $loginArguments = @('sso', 'login')
    } else {
        Ensure-AwsTestCli -MinimumVersion 2.32.0
        $loginArguments = @('login')
    }
    $loginArguments += @('--region', $Region, '--profile', $loginProfile, '--no-cli-pager')
    Write-Host "Complete AWS sign-in in your browser for profile '$loginProfile'. If it does not open, use the URL printed by AWS CLI."
    $loginExit = Invoke-AwsBrowserSignIn $loginArguments
    return (Confirm-AwsLogin $Region $selected $loginExit -ConsoleLogin:(!$isSso))
}
