[CmdletBinding()]
param(
    [string]$BlenderPath = "$env:ProgramFiles/Blender Foundation/Blender 4.2/blender.exe",
    [string]$PythonPath = 'python',
    [string]$Source = "$PSScriptRoot/../../../deathwish-asset/Map/PhysicsLab.blend",
    [string]$Output = "$PSScriptRoot/../../maps/PhysicsLab/PhysicsLab.json"
)

$ErrorActionPreference = 'Stop'
$sourcePath = (Resolve-Path -LiteralPath $Source).ProviderPath
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ([IO.Path]::GetExtension($outputPath) -ne '.json') { throw 'Output must be a JSON file.' }
$temporaryPath = "$outputPath.$([Guid]::NewGuid().ToString('N')).tmp.json"
$toolsPath = "$PSScriptRoot/../../tools/physics_lab"
try {
    & $BlenderPath --background --factory-startup --disable-autoexec $sourcePath --python-exit-code 1 --python "$PSScriptRoot/build_caution_lines.py" --python "$toolsPath/export_map.py" -- --output $temporaryPath
    if ($LASTEXITCODE -ne 0) { throw 'PhysicsLab export failed.' }
    & $PythonPath "$toolsPath/verify_map.py" $temporaryPath
    if ($LASTEXITCODE -ne 0) { throw 'PhysicsLab validation failed.' }

    if ([IO.File]::Exists($outputPath)) {
        [IO.File]::Replace($temporaryPath, $outputPath, [NullString]::Value)
    } else {
        [IO.File]::Move($temporaryPath, $outputPath)
    }
    Write-Output "Exported PhysicsLab to $outputPath"
} finally {
    if ([IO.File]::Exists($temporaryPath)) { [IO.File]::Delete($temporaryPath) }
}
