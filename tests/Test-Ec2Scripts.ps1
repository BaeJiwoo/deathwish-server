# Compatible with Windows PowerShell 5.1 and PowerShell 7.
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'tools/TestEnvironment.ps1')
$sourceRoot = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('deathwish-infra-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$testRoot/infra/ec2" -Force | Out-Null
New-Item -ItemType Directory -Path "$testRoot/tools" -Force | Out-Null
Copy-Item -LiteralPath "$sourceRoot/tools/TestEnvironment.ps1" -Destination "$testRoot/tools/TestEnvironment.ps1"
Copy-Item -LiteralPath "$sourceRoot/infra.ps1" -Destination "$testRoot/infra.ps1"
Copy-Item "$sourceRoot/infra/ec2/*" -Destination "$testRoot/infra/ec2"
$config = Get-Content -Encoding UTF8 "$testRoot/infra/ec2/config.example.json" -Raw | ConvertFrom-Json
$config.allowedCidr = '203.0.113.10/32'
$config | ConvertTo-Json | Write-Utf8File "$testRoot/infra/ec2/config.json"
$global:DeathWishAwsCalls = [System.Collections.Generic.List[string[]]]::new()
$global:DeathWishRemoteScripts = [System.Collections.Generic.List[string]]::new()
$global:DeathWishIncompleteStack = $false
$global:DeathWishForeignStack = $false
$global:DeathWishFailureStage = ''
$global:DeathWishStackId = 'arn:aws:cloudformation:ap-northeast-2:123456789012:stack/deathwish-test/id'
$neighbor = New-Item -ItemType Directory -Path "$testRoot/.local/ec2/package-$([Guid]::NewGuid().ToString('N'))" -Force
$marker = Join-Path $neighbor.FullName 'other-run.txt'
Write-Utf8File -LiteralPath $marker -Value 'other run'

function Assert-PackageCleanup {
    $left = @(Get-ChildItem -LiteralPath "$testRoot/.local/ec2" | Where-Object { $_.Name -notin @($neighbor.Name, 'endpoint.json') })
    if ($left.Count -ne 0 -or !(Test-Path -LiteralPath $marker -PathType Leaf)) {
        throw 'Expected only this run to remove its staging directory, including its publish output and archive.'
    }
}

# All external commands are replaced in this isolated fixture. No AWS resources are touched.
function global:aws {
    $global:LASTEXITCODE = 0
    if ($args -contains '--version') { 'aws-cli/2.42.0 fixture'; return }
    $call = [string[]]$args
    $global:DeathWishAwsCalls.Add($call)
    if ($call.Count -lt 2) { throw 'AWS argument array was not forwarded.' }
    switch ("$($call[0]) $($call[1])") {
        'sts get-caller-identity' { '{"Account":"test"}'; break }
        'cloudformation describe-stacks' {
            $description = if ($global:DeathWishForeignStack) { 'Another application' } else { 'DeathWish disposable EC2 test server (local bots, SSM management)' }
            $outputs = @()
            if (!$global:DeathWishIncompleteStack) {
                foreach ($pair in @{InstanceId='i-test'; BucketName='test-bucket'; PublicIp='203.0.113.20'; ServerPort='7777'}.GetEnumerator()) {
                    $outputs += @{ OutputKey=$pair.Key; OutputValue=$pair.Value }
                }
            }
            @{Stacks=@(@{StackId=$global:DeathWishStackId;Description=$description;Outputs=$outputs})} | ConvertTo-Json -Depth 5
            break
        }
        'cloudformation list-stacks' { '["existing-fixture-stack-id"]'; break }
        'ec2 describe-instances' {
            '{"Reservations":[{"Instances":[{"InstanceId":"i-test","PublicIpAddress":"203.0.113.21","State":{"Name":"running"}}]}]}'
            break
        }
        's3 cp' {
            if ($call[2] -like 's3://*') {
                '{}' | Write-Utf8File -LiteralPath (Join-Path $call[3] 'build.json')
                'service log' | Write-Utf8File -LiteralPath (Join-Path $call[3] 'server.log')
            } elseif (!(Test-Path -LiteralPath $call[2] -PathType Leaf)) {
                throw 'The server archive must exist when upload begins.'
            } elseif ($global:DeathWishFailureStage -eq 'upload') {
                $global:LASTEXITCODE = 1
            }
            break
        }
        'cloudformation list-stack-resources' {
            '{"StackResourceSummaries":[{"LogicalResourceId":"Artifacts","ResourceType":"AWS::S3::Bucket","ResourceStatus":"CREATE_COMPLETE","PhysicalResourceId":"partial-test-bucket"}]}'
            break
        }
        'ssm describe-instance-information' { '{"InstanceInformationList":[{"PingStatus":"Online"}]}'; break }
        'ssm send-command' {
            if ($global:DeathWishFailureStage -eq 'remote') { $global:LASTEXITCODE = 1; break }
            $path = $call[[Array]::IndexOf($call, '--cli-input-json') + 1].Substring(7)
            $request = Get-Content -Encoding UTF8 -LiteralPath $path -Raw | ConvertFrom-Json
            $script = $request.Parameters.commands[0]
            if ($script -match '__[A-Z0-9_]+__') { throw 'Unexpanded deployment placeholder.' }
            if ($script -match 'aws s3 cp' -and $script -notmatch '--region ap-northeast-2\b') {
                throw 'The instance S3 transfer must use the stack region, including on fresh hosts without an AWS CLI profile.'
            }
            if ($request.InstanceIds[0] -ne 'i-test') { throw 'SSM target was lost.' }
            $global:DeathWishRemoteScripts.Add($script)
            '{"Command":{"CommandId":"test-command"}}'
            break
        }
        'ssm list-command-invocations' {
            '{"CommandInvocations":[{"Status":"Success","CommandPlugins":[{"Output":"active\nSERVER_ROOM_COUNT=2 SERVER_TICK_RATE=45\n"}]}]}'
            break
        }
        default { '{}' }
    }
}
function global:dotnet {
    $global:LASTEXITCODE = 0
    if ($args -contains '--list-sdks') { '10.0.404 [fixture]'; return }
    if ($args -contains '--version') { '10.0.404'; return }
    $call = [string[]]$args
    $publish = $call[[Array]::IndexOf($call, '-o') + 1]
    New-Item -ItemType Directory -Force -Path $publish | Out-Null
    Write-Utf8File -LiteralPath "$publish/DeathWish.Server" -Value 'fixture executable'
    if ($global:DeathWishFailureStage -eq 'publish') { $global:LASTEXITCODE = 1 }
    'Simulated publish output must not contaminate the package return value.'
}
function global:tar {
    $global:LASTEXITCODE = 0
    Write-Utf8File -LiteralPath $args[1] -Value 'fixture archive'
    if ($global:DeathWishFailureStage -eq 'archive') { $global:LASTEXITCODE = 1 }
}
function global:git {
    $global:LASTEXITCODE = 0
    if ($args -contains 'rev-parse') { 'fixture-commit' }
}

try {
    $template = Get-Content -Encoding UTF8 "$testRoot/infra/ec2/template.json" -Raw | ConvertFrom-Json
    $userData = $template.Resources.Instance.Properties.UserData.'Fn::Base64'
    if ($userData -notmatch '(?m)^command -v aws .+\|\| dnf install -y awscli-2$') {
        throw 'Expected cloud-init to reuse the AMI CLI or install the Amazon Linux 2023 AWS CLI RPM.'
    }
    foreach ($action in @('validate','up','deploy','status','logs','collect','down')) {
        if ($action -in @('up','deploy','status')) {
            $endpoint = & "$testRoot/infra.ps1" $action -PassThru
            $expectedRate = if ($action -eq 'status') { 45 } else { $config.tickRate }
            if ($endpoint -is [array] -or $endpoint.host -ne '203.0.113.21' -or $endpoint.tickRate -ne $expectedRate -or $endpoint.stackId -cne $global:DeathWishStackId) {
                throw 'Expected the verified public IP, stack identity and active tick rate.'
            }
            Assert-PackageCleanup
        } elseif ($action -eq 'collect') {
            & "$testRoot/infra.ps1" $action -CollectDirectory "$testRoot/server-result" -CollectStartedUtc '2026-11-28T09:00:00+09:00' -CollectFinishedUtc '2026-11-28T09:00:04+09:00' -ExpectedStackId $global:DeathWishStackId
            if ($global:DeathWishRemoteScripts[-1] -notmatch "first='2026-11-28T00:00:00\.0000000\+00:00'") { throw 'Collection did not receive normalized UTC bounds.' }
            if (!(Test-Path "$testRoot/server-result/server.log")) { throw 'Collection was not published.' }
        } else { & "$testRoot/infra.ps1" $action }
    }
    if (Test-Path "$testRoot/.local/ec2/endpoint.json") { throw 'Endpoint was not removed on down.' }
    if ($global:DeathWishRemoteScripts.Count -ne 5) { throw 'Expected deploy, redeploy, status, logs and collect commands.' }
    $delete = $global:DeathWishAwsCalls | Where-Object { $_[0] -eq 's3' -and $_[1] -eq 'rm' }
    if ($delete[2] -ne 's3://test-bucket/') { throw 'Deletion must use the bucket from live stack outputs.' }
    foreach ($failure in @{publish='Linux publish failed'; archive='Server packaging failed'; upload='AWS CLI failed: s3 cp'; remote='AWS CLI failed: ssm send-command'}.GetEnumerator()) {
        $global:DeathWishFailureStage = $failure.Key
        $message = ''
        try { & "$testRoot/infra.ps1" deploy } catch { $message = $_.Exception.Message }
        if (!$message.StartsWith($failure.Value)) { throw "Expected the $($failure.Key) error to be preserved. Got '$message'." }
        Assert-PackageCleanup
        if (!(Test-Path -LiteralPath "$testRoot/server-result/server.log" -PathType Leaf)) { throw 'Collected data was removed.' }
    }
    $global:DeathWishFailureStage = ''
    $global:DeathWishIncompleteStack = $true
    & "$testRoot/infra.ps1" down
    $partialDelete = $global:DeathWishAwsCalls | Where-Object { $_[0] -eq 's3' -and $_[1] -eq 'rm' -and $_[2] -eq 's3://partial-test-bucket/' }
    if (!$partialDelete) { throw 'Incomplete stack bucket cleanup was skipped.' }
    $global:DeathWishForeignStack = $true
    foreach ($action in @('up','collect','down')) {
        $count = $global:DeathWishAwsCalls.Count
        $rejected = $false
        try { & "$testRoot/infra.ps1" $action } catch { $rejected = $_.Exception.Message -like '*does not match the DeathWish*' }
        if (!$rejected) { throw "Unexpected behavior with foreign stack for $action" }
        $later = $global:DeathWishAwsCalls | Select-Object -Skip $count
        if ($later | Where-Object { $_[1] -in @('deploy','send-command','rm','delete-stack') }) { throw 'Modified unrelated stack.' }
    }
    $global:DeathWishForeignStack = $false
    foreach ($action in @('collect','down')) {
        $rejected = $false
        try { & "$testRoot/infra.ps1" $action -ExpectedStackId 'different-identity' } catch { $rejected = $_.Exception.Message -like '*identity has changed*' }
        if (!$rejected) { throw 'Replacement stack was accepted.' }
    }
    Write-Host 'PASS EC2 script orchestration using stubbed AWS/build commands (not a live AWS deployment).'
} finally {
    Remove-Item Function:\aws, Function:\dotnet, Function:\tar, Function:\git
    $resolved = [System.IO.Path]::GetFullPath($testRoot)
    $allowed = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd('\') + '\deathwish-infra-test-'
    if (!$resolved.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
