# Shared by test entry points; compatible with Windows PowerShell 5.1 and PowerShell 7.
function Write-Utf8File {
    param(
        [Parameter(Mandatory=$true, Position=0)][Alias('LiteralPath')][string]$Path,
        [Parameter(ValueFromPipeline=$true)][AllowEmptyString()][string]$Value
    )
    begin { $lines = New-Object 'System.Collections.Generic.List[string]' }
    process { $lines.Add($Value) }
    end {
        $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
        [IO.File]::WriteAllText($resolved, ($lines -join [Environment]::NewLine), (New-Object Text.UTF8Encoding $false))
    }
}

function Limit-UnitInterval([double]$Value) {
    return [Math]::Min(1.0, [Math]::Max(0.0, $Value))
}

function Assert-TestEnvironment {
    param([switch]$DotNet, [switch]$LocalRuntime, [switch]$Aws, [switch]$Tar, [switch]$Git, [switch]$Drawing)
    if ($Drawing) {
        if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
            throw 'PNG reports require Windows System.Drawing. PowerShell 7 is not required.'
        }
        try {
            Add-Type -AssemblyName System.Drawing
            $probe = New-Object Drawing.Bitmap 1,1
            $probe.Dispose()
        } catch { throw "Windows image rendering is unavailable: $($_.Exception.Message)" }
    }
    foreach ($item in @(@{Needed=$DotNet;Name='dotnet'},@{Needed=$Aws;Name='aws'},@{Needed=$Tar;Name='tar'},@{Needed=$Git;Name='git'})) {
        if ($item.Needed -and !(Get-Command $item.Name -ErrorAction SilentlyContinue)) {
            throw "Required program '$($item.Name)' was not found in PATH. See docs/TestQuickStart.md."
        }
    }
    if ($DotNet) {
        $selected = & dotnet --version
        if ($LASTEXITCODE -ne 0 -or $selected -notmatch '^(\d+)\.' -or [int]$Matches[1] -lt 10) {
            throw "This project targets net10.0. Check the selected SDK with dotnet --version in this directory (requires 10 or later)."
        }
    }
    if ($LocalRuntime) {
        $runtimes = & dotnet --list-runtimes
        if ($LASTEXITCODE -ne 0 -or !($runtimes -match '^Microsoft\.NETCore\.App 10\.')) {
            throw 'The local server and bot need Microsoft.NETCore.App 10. Check dotnet --list-runtimes.'
        }
    }
    if ($Aws) {
        $version = & aws --version
        if ($LASTEXITCODE -ne 0 -or $version -notmatch '^aws-cli/2\.') {
            throw 'EC2 operations require AWS CLI v2. Check aws --version.'
        }
    }
}
