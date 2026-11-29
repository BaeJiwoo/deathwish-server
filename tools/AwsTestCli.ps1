# Shared by the Windows AWS test launcher.
function Enable-AwsTestCli {
    param([version]$MinimumVersion)

    $onPath = @(Get-Command aws -CommandType Application -All -ErrorAction SilentlyContinue)
    $candidates = @($onPath | ForEach-Object { $_.Source })
    $candidates += Join-Path $env:LOCALAPPDATA 'Programs\Amazon\AWSCLIV2\aws.exe'
    $candidates += Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Amazon\AWSCLIV2\aws.exe'

    # The installer can change the registry PATH while this PowerShell still holds the old value.
    foreach ($scope in @('User', 'Machine')) {
        $registered = [Environment]::GetEnvironmentVariable('Path', $scope)
        foreach ($entry in ($registered -split ';')) {
            if ($entry) {
                $directory = [Environment]::ExpandEnvironmentVariables($entry.Trim('"'))
                if ([IO.Path]::IsPathRooted($directory)) {
                    $candidates += [IO.Path]::Combine($directory, 'aws.exe')
                }
            }
        }
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (!([IO.File]::Exists($candidate))) { continue }
        # Older CLIs sometimes write their version to stderr on Windows PowerShell 5.1.
        $versionOutput = & { $ErrorActionPreference = 'Continue'; & $candidate --version 2>&1 } | Out-String
        if ($LASTEXITCODE -ne 0 -or $versionOutput -notmatch '(?m)^aws-cli/(2\.\d+\.\d+)\b') { continue }
        if ([version]$Matches[1] -lt $MinimumVersion) { continue }
        if (!$onPath.Count -or $onPath[0].Source -ne $candidate) {
            $directory = [IO.Path]::GetDirectoryName($candidate)
            $env:Path = "$directory;$env:Path"
        }
        return $true
    }
    return $false
}

function Install-AwsTestCliMsi {
    $uri = 'https://awscli.amazonaws.com/AWSCLIV2-User.msi'
    $installer = Join-Path ([IO.Path]::GetTempPath()) ('deathwish-awscli-' + [guid]::NewGuid().ToString('N') + '.msi')
    try {
        Write-Host 'Downloading the AWS CLI installer for your Windows user account...'
        $originalTls = [Net.ServicePointManager]::SecurityProtocol
        try {
            if ($PSVersionTable.PSVersion.Major -le 5 -and [int]$originalTls -ne 0) {
                [Net.ServicePointManager]::SecurityProtocol = $originalTls -bor [Net.SecurityProtocolType]::Tls12
            }
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $installer -TimeoutSec 300 -ErrorAction Stop
        } catch {
            throw "Could not download the AWS CLI installer from $uri. Check your connection and rerun the test. $($_.Exception.Message)"
        } finally {
            if ([Net.ServicePointManager]::SecurityProtocol -ne $originalTls) {
                [Net.ServicePointManager]::SecurityProtocol = $originalTls
            }
        }

        $signature = Get-AuthenticodeSignature -LiteralPath $installer -ErrorAction Stop
        if ($signature.Status -ne 'Valid' -or !$signature.SignerCertificate) {
            throw "AWS CLI installer signature verification failed ($($signature.Status))."
        }
        $flags = [Security.Cryptography.X509Certificates.X500DistinguishedNameFlags]'UseNewLines, DoNotUseQuotes'
        $subject = $signature.SignerCertificate.SubjectName.Decode($flags)
        if ($subject -notmatch '(?m)^O=(Amazon Web Services, Inc\.|Amazon\.com Services LLC|Amazon\.com, Inc\.)\r?$') {
            throw 'The AWS CLI installer was not signed by an AWS publisher.'
        }

        Write-Host 'Complete the AWS CLI setup window. This test will continue as soon as it closes.'
        $msiexec = Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'
        $process = Start-Process -FilePath $msiexec -ArgumentList "/i `"$installer`" /norestart" -PassThru -Wait -ErrorAction Stop
        switch ($process.ExitCode) {
            0    { return }
            3010 { Write-Host 'Windows Installer requested a restart. Checking whether the CLI is already usable.'; return }
            1602 { throw 'AWS CLI installation was cancelled. Rerun the test when ready.' }
            1618 { throw 'Another Windows installation is in progress. Finish it, then rerun the test.' }
            default { throw "AWS CLI setup stopped with Windows Installer exit code $($process.ExitCode)." }
        }
    } finally {
        if ([IO.File]::Exists($installer)) { Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue }
    }
}

function Ensure-AwsTestCli {
    param([version]$MinimumVersion = [version]'2.0.0')

    if (Enable-AwsTestCli -MinimumVersion $MinimumVersion) { return }
    if (![Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
        throw 'The AWS CLI installation window requires 64-bit Windows.'
    }
    Install-AwsTestCliMsi
    if (!(Enable-AwsTestCli -MinimumVersion $MinimumVersion)) {
        throw "AWS CLI v2 $MinimumVersion or later is still unavailable after setup. Check aws --version in a new PowerShell window and restart Windows if requested."
    }
}
