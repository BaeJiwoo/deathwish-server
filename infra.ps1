# Compatible with Windows PowerShell 5.1 and PowerShell 7.
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)]
    [ValidateSet('up','deploy','status','logs','collect','down','validate')][string]$Action,
    [string]$Config,
    [string]$CollectDirectory,
    [DateTimeOffset]$CollectStartedUtc,
    [DateTimeOffset]$CollectFinishedUtc,
    [string]$ExpectedStackId,
    [switch]$PassThru
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/tools/TestEnvironment.ps1"
$repo = $PSScriptRoot
if (!$Config) { $Config = Join-Path $repo 'infra/ec2/config.json' }
$stateDirectory = Join-Path $repo '.local/ec2'
$template = Join-Path $repo 'infra/ec2/template.json'
if (!(Test-Path -LiteralPath $Config)) { throw "Copy infra/ec2/config.example.json to infra/ec2/config.json first." }
$settings = Get-Content -Encoding UTF8 -LiteralPath $Config -Raw | ConvertFrom-Json
if ($settings.stackName -notmatch '^[a-zA-Z][a-zA-Z0-9-]{0,100}$' -or
    $settings.region -notmatch '^[a-z]{2}(-[a-z]+)+-\d+$' -or
    $settings.instanceType -notin @('t3.small','t3.medium','c7i.large','c7i.xlarge','c7i.2xlarge') -or
    $settings.serverPort -lt 1024 -or $settings.serverPort -gt 65535 -or
    $settings.roomCount -lt 1 -or $settings.roomCount -gt 100 -or
    $settings.tickRate -lt 1 -or $settings.tickRate -gt 240) { throw 'Invalid EC2 configuration.' }
foreach ($field in @('serverPort','roomCount','tickRate')) {
    if ([string]$settings.$field -notmatch '^\d+$') { throw "$field must be an integer." }
}
$templateData = Get-Content -Encoding UTF8 -LiteralPath $template -Raw | ConvertFrom-Json
$scopedCollect = $PSBoundParameters.ContainsKey('CollectStartedUtc')
if ($scopedCollect -ne $PSBoundParameters.ContainsKey('CollectFinishedUtc') -or
    ($scopedCollect -and ($Action -ne 'collect' -or $CollectFinishedUtc -lt $CollectStartedUtc))) {
    throw 'Provide both ordered UTC timestamps for collect.'
}
if ($Action -eq 'validate') { Write-Host 'EC2 settings checked. CloudFormation template JSON parsed.'; return }
Assert-TestEnvironment -Aws
if ($Action -in @('up','deploy')) { Assert-TestEnvironment -DotNet -Tar -Git }
New-Item -ItemType Directory -Force -Path $stateDirectory | Out-Null

function Invoke-Aws([string[]]$Arguments) {
    $common = @('--region', $settings.region, '--no-cli-pager', '--output', 'json')
    if ($settings.profile) { $common += @('--profile', $settings.profile) }
    $result = & aws @Arguments @common
    if ($LASTEXITCODE -ne 0) { throw "AWS CLI failed: $($Arguments[0]) $($Arguments[1])" }
    return ($result -join "`n")
}
function Get-StackOutputs([switch]$AllowIncomplete) {
    $data = Invoke-Aws -Arguments @('cloudformation','describe-stacks','--stack-name',$settings.stackName) | ConvertFrom-Json
    if ($data.Stacks.Count -ne 1 -or $data.Stacks[0].Description -cne $templateData.Description) {
        throw "Stack '$($settings.stackName)' does not match the DeathWish test stack."
    }
    $actualId = $data.Stacks[0].StackId
    if (!$actualId -or ($ExpectedStackId -and $ExpectedStackId -cne $actualId)) {
        throw "CloudFormation stack identity has changed for '$($settings.stackName)'."
    }
    $outputs = @{StackId=$actualId}
    foreach ($entry in $data.Stacks[0].Outputs) { $outputs[$entry.OutputKey] = $entry.OutputValue }
    if (!$AllowIncomplete -and (!$outputs.InstanceId -or !$outputs.BucketName)) { throw 'Stack has no deployed instance outputs.' }
    return $outputs
}
function Save-Endpoint($Outputs, [int]$ActiveTickRate) {
    $data = Invoke-Aws -Arguments @('ec2','describe-instances','--instance-ids',$Outputs.InstanceId) | ConvertFrom-Json
    $instance = $data.Reservations[0].Instances[0]
    if ($instance.InstanceId -ne $Outputs.InstanceId -or $instance.State.Name -ne 'running' -or !$instance.PublicIpAddress) {
        throw "No running public endpoint for instance $($Outputs.InstanceId)."
    }
    $endpoint = [pscustomobject]@{ host=$instance.PublicIpAddress; port=[int]$Outputs.ServerPort; stackName=$settings.stackName;
        region=$settings.region; instanceId=$Outputs.InstanceId; stackId=$Outputs.StackId; tickRate=$ActiveTickRate;
        updatedUtc=[DateTimeOffset]::UtcNow.ToString('O') }
    $cachePath = Join-Path $stateDirectory 'endpoint.json'
    $tempPath = Join-Path $stateDirectory ([Guid]::NewGuid().ToString('N') + '.json')
    try {
        $endpoint | ConvertTo-Json | Write-Utf8File -LiteralPath $tempPath
        try { [IO.File]::Move($tempPath, $cachePath) }
        catch [IO.IOException] {
            if (![IO.File]::Exists($cachePath)) { throw }
            [IO.File]::Replace($tempPath, $cachePath, [NullString]::Value)
        }
    } finally {
        if (Test-Path -LiteralPath $tempPath) { Remove-Item -LiteralPath $tempPath }
    }
    Write-Host "Server endpoint: $($endpoint.host):$($endpoint.port)"
    if ($PassThru) { return $endpoint }
}
function Invoke-Remote([string]$Script, $Outputs) {
    $requestPath = Join-Path $stateDirectory ('ssm-' + [Guid]::NewGuid().ToString('N') + '.json')
    try {
        @{ DocumentName='AWS-RunShellScript'; InstanceIds=@($Outputs.InstanceId);
           Parameters=@{ commands=@($Script.Replace("`r`n","`n")); executionTimeout=@('600') } } |
            ConvertTo-Json -Depth 6 | Write-Utf8File -LiteralPath $requestPath
        $response = Invoke-Aws -Arguments @('ssm','send-command','--cli-input-json',"file://$requestPath") | ConvertFrom-Json
    } finally {
        if (Test-Path -LiteralPath $requestPath) { Remove-Item -LiteralPath $requestPath }
    }
    $commandId = $response.Command.CommandId
    $deadline = [DateTime]::UtcNow.AddMinutes(12)
    do {
        Start-Sleep -Seconds 2
        $list = Invoke-Aws -Arguments @('ssm','list-command-invocations','--command-id',$commandId,'--details') | ConvertFrom-Json
        $item = $list.CommandInvocations | Select-Object -First 1
        if ($item -and $item.Status -notin @('Pending','InProgress','Delayed')) {
            $output = ($item.CommandPlugins | ForEach-Object { $_.Output }) -join "`n"
            if ($item.Status -ne 'Success') { throw "SSM command $commandId failed ($($item.Status)):`n$output" }
            return $output
        }
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "SSM command timed out: $commandId. Check AWS Systems Manager command history."
}
function Wait-ManagedInstance($Outputs) {
    $deadline = [DateTime]::UtcNow.AddMinutes(10)
    do {
        $data = Invoke-Aws -Arguments @('ssm','describe-instance-information','--filters',"Key=InstanceIds,Values=$($Outputs.InstanceId)") | ConvertFrom-Json
        if ($data.InstanceInformationList | Where-Object PingStatus -eq 'Online') { return }
        Start-Sleep -Seconds 5
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'EC2 did not register with SSM. Check instance role, network and cloud-init logs.'
}
function New-ServerPackage([string]$Directory, [string]$Release) {
    $publishPath = Join-Path $Directory 'publish'
    & dotnet publish "$repo/src/DeathWish.Server" -c Release -r linux-x64 --self-contained true -o $publishPath -m:1 -nr:false -p:UseSharedCompilation=false | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Linux publish failed; no infrastructure changes have been made.' }
    $commit = & git -C $repo rev-parse HEAD
    $dirty = @(& git -C $repo status --porcelain).Count -gt 0
    @{ commit=$commit; hasUncommittedChanges=$dirty; release=$release; builtUtc=[DateTimeOffset]::UtcNow.ToString('O') } |
        ConvertTo-Json | Write-Utf8File -LiteralPath "$publishPath/build.json"
    $archive = Join-Path $Directory 'server.tar.gz'
    & tar -czf $archive -C $publishPath .
    if ($LASTEXITCODE -ne 0) { throw 'Server packaging failed.' }
    return @{ release=$release; archive=$archive; sha256=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() }
}

$null = Invoke-Aws -Arguments @('sts','get-caller-identity')
if ($Action -eq 'up') {
    $existing = Invoke-Aws -Arguments @('cloudformation','list-stacks','--query',
        "StackSummaries[?StackName=='$($settings.stackName)' && StackStatus!='DELETE_COMPLETE'].StackId") | ConvertFrom-Json
    if ($existing) { $null = Get-StackOutputs -AllowIncomplete }
    $cidr = [string]$settings.allowedCidr
    if ($cidr -eq 'auto') { $cidr = (Invoke-RestMethod 'https://checkip.amazonaws.com').Trim() + '/32' }
    $ip = $null
    if ($cidr -notmatch '^(.+)/32$' -or ![System.Net.IPAddress]::TryParse($Matches[1], [ref]$ip) -or
        $ip.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) { throw 'allowedCidr must be auto or a public IPv4 /32.' }
    $null = Invoke-Aws -Arguments @('cloudformation','validate-template','--template-body',"file://$template")
}
if ($Action -in @('up','deploy')) {
    if ($Action -eq 'deploy') { $outputs = Get-StackOutputs }
    $release = [Guid]::NewGuid().ToString('N')
    $stateRoot = (Get-Item -LiteralPath $stateDirectory).FullName
    $packagePath = Join-Path $stateRoot "package-$release"
    $packageDirectory = New-Item -ItemType Directory -Path $packagePath
    try {
        $package = New-ServerPackage -Directory $packageDirectory.FullName -Release $release
        if ($Action -eq 'up') {
            Write-Host "Creating/updating $($settings.stackName) in $($settings.region); EC2/EBS/public IPv4 charges apply."
            $null = Invoke-Aws -Arguments @('cloudformation','deploy','--template-file',$template,'--stack-name',$settings.stackName,
                '--capabilities','CAPABILITY_IAM','--no-fail-on-empty-changeset','--parameter-overrides',
                "AllowedCidr=$cidr","InstanceType=$($settings.instanceType)","ServerPort=$($settings.serverPort)")
            $outputs = Get-StackOutputs
        }
        Wait-ManagedInstance $outputs
        $null = Invoke-Aws -Arguments @('s3','cp',$package.archive,"s3://$($outputs.BucketName)/releases/$($package.release).tar.gz")
    } finally {
        $owned = Get-Item -LiteralPath $packageDirectory.FullName
        if (!$owned.PSIsContainer -or $owned.Parent.FullName -ne $stateRoot -or $owned.Name -cne "package-$release" -or
            ($owned.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unsafe package cleanup path: $($owned.FullName)"
        }
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
    $script = Get-Content -Encoding UTF8 -LiteralPath "$repo/infra/ec2/deploy.sh" -Raw
    $script = $script.Replace('__REGION__',$settings.region).Replace('__BUCKET__',$outputs.BucketName).Replace('__RELEASE__',$package.release).
        Replace('__SHA256__',$package.sha256).Replace('__PORT__',[string]$outputs.ServerPort).
        Replace('__ROOMS__',[string]$settings.roomCount).Replace('__TICK_RATE__',[string]$settings.tickRate)
    Write-Host (Invoke-Remote $script $outputs)
    Save-Endpoint $outputs $settings.tickRate
    return
}

$outputs = Get-StackOutputs -AllowIncomplete:($Action -eq 'down')
if ($Action -eq 'status') {
    $statusCommand = @'
set -eu
systemctl is-active --quiet deathwish
systemctl show deathwish --property Environment --value | tr ' ' '\n' | grep -E '^SERVER_TICK_RATE=[0-9]+$'
'@
    $status = Invoke-Remote $statusCommand $outputs
    if ($status -notmatch '(?:^|\s)SERVER_TICK_RATE=([0-9]+)(?:\s|$)') {
        throw 'Could not determine the running DeathWish tick rate.'
    }
    $rate = [int]$Matches[1]
    Write-Host "Service active; server tick rate $rate Hz"
    Save-Endpoint $outputs $rate
} elseif ($Action -eq 'logs') {
    Write-Host (Invoke-Remote 'journalctl -u deathwish -n 100 --no-pager' $outputs)
} elseif ($Action -eq 'collect') {
    $run = [Guid]::NewGuid().ToString('N')
    $destination = if ($CollectDirectory) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($CollectDirectory) } else { Join-Path $repo "test-results/ec2-$run" }
    if (Test-Path -LiteralPath $destination) { throw "Collect destination already exists: $destination" }
    $script = Get-Content -Encoding UTF8 -LiteralPath "$repo/infra/ec2/collect.sh" -Raw
    if ($scopedCollect) {
        $first = $CollectStartedUtc.ToUniversalTime().ToString('O')
        $last = $CollectFinishedUtc.ToUniversalTime().ToString('O')
    } else { $first = ''; $last = '' }
    $script = $script.Replace('__REGION__',$settings.region).Replace('__BUCKET__',$outputs.BucketName).Replace('__RUN__',$run).Replace('__FIRST__',$first).Replace('__LAST__',$last)
    Write-Host (Invoke-Remote $script $outputs)
    $staging = "$destination.partial-$run"
    $null = New-Item -ItemType Directory -Path $staging -Force
    $null = Invoke-Aws -Arguments @('s3','cp',"s3://$($outputs.BucketName)/results/$run/",$staging,'--recursive')
    foreach ($requiredFile in @('build.json','server.log')) {
        if (!(Test-Path -LiteralPath (Join-Path $staging $requiredFile) -PathType Leaf)) {
            throw "Collected files are incomplete. Inspect $staging and retry collect."
        }
    }
    [IO.Directory]::Move($staging, $destination)
    Write-Host "Collected: $destination"
} elseif ($Action -eq 'down') {
    # Resolve the bucket from the live named stack, never from an arbitrary local bucket setting.
    $bucketName = $outputs.BucketName
    if (!$bucketName) {
        $resources = Invoke-Aws -Arguments @('cloudformation','list-stack-resources','--stack-name',$outputs.StackId) | ConvertFrom-Json
        $bucket = $resources.StackResourceSummaries | Where-Object {
            $_.LogicalResourceId -eq 'Artifacts' -and $_.ResourceType -eq 'AWS::S3::Bucket' -and $_.ResourceStatus -ne 'DELETE_COMPLETE'
        } | Select-Object -First 1
        $bucketName = $bucket.PhysicalResourceId
    }
    if ($bucketName) { $null = Invoke-Aws -Arguments @('s3','rm',"s3://$bucketName/",'--recursive') }
    $null = Invoke-Aws -Arguments @('cloudformation','delete-stack','--stack-name',$outputs.StackId)
    $null = Invoke-Aws -Arguments @('cloudformation','wait','stack-delete-complete','--stack-name',$outputs.StackId)
    $endpointPath = Join-Path $stateDirectory 'endpoint.json'
    if (Test-Path -LiteralPath $endpointPath) {
        $saved = Get-Content -Encoding UTF8 -LiteralPath $endpointPath -Raw | ConvertFrom-Json
        if ($saved.stackId -eq $outputs.StackId -or (!$saved.stackId -and $saved.stackName -eq $settings.stackName -and $saved.region -eq $settings.region)) { Remove-Item -LiteralPath $endpointPath }
    }
    Write-Host 'Test stack deleted.'
}
