# Run with either Windows PowerShell 5.1 or PowerShell 7.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. "$repo/tools/TestEnvironment.ps1"
$files = @(
    'start-aws-test.ps1','start-local-test.ps1','pipeline.ps1','test.ps1','infra.ps1','report.ps1',
    'tools/TestEnvironment.ps1','tools/AwsTestIdentity.ps1','tools/AwsTestCli.ps1',
    'tests/Test-Reports.ps1','tests/Test-Ec2Scripts.ps1','tests/Test-PipelineCleanup.ps1',
    'tests/Test-AwsTestLauncher.ps1','tests/Test-AwsTestIdentity.ps1','tests/Test-AwsTestCli.ps1'
)
foreach ($file in $files) {
    $tokens=$null; $errors=$null
    $null = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repo $file), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ($errors | Out-String) }
}
$fixture = Join-Path $repo ('test-results/shell-compatibility-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
$unicode = [string][char]0xD14C + [char]0xC2A4 + [char]0xD2B8
@{name=$unicode} | ConvertTo-Json | Write-Utf8File "$fixture/unicode.json"
$bytes=[IO.File]::ReadAllBytes("$fixture/unicode.json")
if ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) { throw 'JSON must be UTF-8 without BOM.' }
$decoded=Get-Content -LiteralPath "$fixture/unicode.json" -Raw -Encoding UTF8 | ConvertFrom-Json
if ($decoded.name -cne $unicode) { throw 'Unicode JSON round trip failed.' }
foreach ($count in @(0,1,2)) {
    $items=New-Object 'System.Collections.Generic.List[object]'
    for ($i=0; $i -lt $count; $i++) { $items.Add(@{index=$i}) }
    $json=ConvertTo-Json -InputObject @($items.ToArray()) -Depth 6
    if (!$json.TrimStart().StartsWith('[') -or !$json.TrimEnd().EndsWith(']')) { throw 'Run manifest lost its array shape.' }
}
if ((Limit-UnitInterval 0.42) -ne 0.42 -or (Limit-UnitInterval -1) -ne 0 -or (Limit-UnitInterval 2) -ne 1) { throw 'Chart normalization failed.' }
Assert-TestEnvironment -Drawing
function dotnet {
    $global:LASTEXITCODE=0
    if ($args -contains '--list-sdks') { '10.0.404 [fixture]'; return }
    if ($args -contains '--list-runtimes') { 'Microsoft.NETCore.App 11.0.0 [fixture]'; return }
    '9.0.100'
}
try {
    $rejected=$false
    try { Assert-TestEnvironment -DotNet } catch { $rejected=$true }
    if (!$rejected) { throw 'SDK selected by the current directory was not checked.' }
    $rejected=$false
    try { Assert-TestEnvironment -LocalRuntime } catch { $rejected=$true }
    if (!$rejected) { throw 'Missing local net10 runtime was not reported.' }
} finally { Remove-Item Function:\dotnet }
Write-Host "PASS PowerShell $($PSVersionTable.PSVersion): script parsing, Unicode, BOM-free JSON, array shape, chart math and prerequisite checks."
