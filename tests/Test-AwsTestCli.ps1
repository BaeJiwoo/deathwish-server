# No network access or software installation is performed.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. "$repo/tools/AwsTestCli.ps1"

function Assert-Fails([scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        return
    }
    throw "Expected a failure containing '$Expected'."
}

$fixture = Join-Path $repo ('test-results/aws-cli-' + [guid]::NewGuid().ToString('N'))
$first = Join-Path $fixture 'first'
$second = Join-Path $fixture 'second'
$null = New-Item -ItemType Directory -Path $first, $second -Force
[IO.File]::WriteAllText("$first/aws.cmd", "@echo aws-cli/1.40.0 fixture`r`n@exit /b 0`r`n")
[IO.File]::WriteAllText("$second/aws.cmd", "@echo aws-cli/2.32.0 fixture`r`n@exit /b 0`r`n")
$previousPath = $env:Path
try {
    $env:Path = "$first;$second;$previousPath"
    & {
        function Install-AwsTestCliMsi { throw 'Unexpected installer.' }
        Ensure-AwsTestCli -MinimumVersion 2.32.0
        $pathWithUsableCli = $env:Path
        Ensure-AwsTestCli
        if ($env:Path -ne $pathWithUsableCli -or (& aws --version) -notlike 'aws-cli/2.32.0*') {
            throw 'The selected CLI was not retained in this terminal.'
        }
    }
} finally { $env:Path = $previousPath }

& {
    function Enable-AwsTestCli([version]$MinimumVersion) {
        if ($MinimumVersion -ne [version]'2.32.0') { throw 'Version requirement lost.' }
        return $script:usable
    }
    function Install-AwsTestCliMsi { $script:installCount++; $script:usable = $script:setupWorks }
    $script:installCount = 0
    $script:setupWorks = $true
    $script:usable = $false
    Ensure-AwsTestCli -MinimumVersion 2.32.0
    Ensure-AwsTestCli -MinimumVersion 2.32.0
    if ($script:installCount -ne 1) { throw 'Missing CLI should cause exactly one installation.' }
    $script:setupWorks = $false
    $script:usable = $false
    Assert-Fails { Ensure-AwsTestCli -MinimumVersion 2.32.0 } 'unavailable after setup'
}

& {
    function Invoke-WebRequest([switch]$UseBasicParsing, $Uri, $OutFile, $TimeoutSec, $ErrorAction) {
        if ($Uri -ne 'https://awscli.amazonaws.com/AWSCLIV2-User.msi' -or $TimeoutSec -le 0) { throw 'Unexpected download.' }
        $script:installerPath = $OutFile
        [IO.File]::WriteAllText($OutFile, 'fixture')
        if ($script:downloadFailure) { throw 'timeout' }
    }
    function Get-AuthenticodeSignature($LiteralPath, $ErrorAction) {
        $dn = New-Object Security.Cryptography.X509Certificates.X500DistinguishedName $script:signer
        return @{ Status = $script:signatureStatus; SignerCertificate = @{ SubjectName = $dn } }
    }
    function Start-Process($FilePath, $ArgumentList, [switch]$PassThru, [switch]$Wait, $ErrorAction) {
        if (!$Wait -or !$PassThru -or $FilePath -notlike '*\msiexec.exe' -or $ArgumentList -ne "/i `"$script:installerPath`" /norestart") {
            throw 'Expected the interactive installer to run and wait.'
        }
        $script:launched++
        return @{ ExitCode = $script:installerExitCode }
    }

    $script:launched = 0
    $script:downloadFailure = $true
    Assert-Fails { Install-AwsTestCliMsi } 'Could not download'
    $script:downloadFailure = $false
    $script:signer = 'CN=Test publisher,O="Amazon Web Services, Inc.",C=US'
    $script:signatureStatus = 'HashMismatch'
    Assert-Fails { Install-AwsTestCliMsi } 'signature verification failed'
    $script:signatureStatus = 'Valid'
    $script:signer = 'CN="Amazon Web Services, Inc.",O=Different publisher,C=US'
    Assert-Fails { Install-AwsTestCliMsi } 'AWS publisher'
    if ($script:launched -ne 0) { throw 'Unexpected installer execution before verification.' }

    $script:signer = 'CN=Test publisher,O="Amazon Web Services, Inc.",C=US'
    $script:installerExitCode = 1602
    Assert-Fails { Install-AwsTestCliMsi } 'cancelled'
    $script:installerExitCode = 1618
    Assert-Fails { Install-AwsTestCliMsi } 'Another Windows installation'
    $script:installerExitCode = 1603
    Assert-Fails { Install-AwsTestCliMsi } '1603'
    foreach ($code in @(0, 3010)) {
        $script:installerExitCode = $code
        Install-AwsTestCliMsi
    }
    if ($script:launched -ne 5 -or (Test-Path -LiteralPath $script:installerPath)) {
        throw 'Installer wait or downloaded file cleanup failed.'
    }
}
Write-Host "PASS PowerShell $($PSVersionTable.PSVersion): AWS CLI selection, install, publisher validation, cancellation and restart handling."
