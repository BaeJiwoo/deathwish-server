[CmdletBinding()]
param(
    [string]$UnityProject = (Join-Path $PSScriptRoot '../../../deathwish-client'),
    [string]$UnityEditorRoot = 'C:/Program Files/Unity/Hub/Editor/6000.3.11f1/Editor'
)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath $UnityProject).Path
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path

# Repair the project-opening blocker even if the later client build cannot complete.
& (Join-Path $PSScriptRoot 'Repair-Manifest.ps1') -UnityProject $project
$settings = Get-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectSettings.asset') -Raw
if ($settings -match 'activeInputHandler: 1\s') {
    throw 'Set Active Input Handling to Input Manager (Old) or Both in Unity Player Settings, then rerun.'
}
$packagePath = Join-Path $UnityEditorRoot 'Data/Resources/PackageManager/BuiltInPackages/com.unity.ugui/package.json'
$package = [IO.File]::ReadAllText($packagePath) | ConvertFrom-Json
if ($package.name -ne 'com.unity.ugui' -or $package.version -ne '2.0.0') {
    throw 'This scene requires the Unity 6 built-in com.unity.ugui 2.0.0 package.'
}
$manifestPath = Join-Path $project 'Packages/manifest.json'
$manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
$existingUiVersion = $manifest.dependencies.'com.unity.ugui'
$existingPhysicsVersion = $manifest.dependencies.'com.unity.modules.physics'
$existingAnimationVersion = $manifest.dependencies.'com.unity.modules.animation'
$existingAudioVersion = $manifest.dependencies.'com.unity.modules.audio'
if ($null -ne $existingUiVersion -and $existingUiVersion -ne $package.version) {
    throw 'The project has a different uGUI version. Resolve the version before installing this scene.'
}
$destination = Join-Path $project 'Assets/DeathWish'
$legacyRoot = Join-Path $project 'Assets/DeathWishMovement'
foreach ($suffix in '', '.meta') {
    if ((Test-Path -LiteralPath ($legacyRoot + $suffix)) -and (Test-Path -LiteralPath ($destination + $suffix))) {
        throw "Asset layout collision: both $legacyRoot$suffix and $destination$suffix exist."
    }
}
# Keep the original folder GUID and any project-owned assets on upgrades.
foreach ($suffix in '', '.meta') {
    if (Test-Path -LiteralPath ($legacyRoot + $suffix)) {
        Rename-Item -LiteralPath ($legacyRoot + $suffix) -NewName ("DeathWish" + $suffix)
    }
}
$buildSettingsPath = Join-Path $project 'ProjectSettings/EditorBuildSettings.asset'
if (Test-Path -LiteralPath $buildSettingsPath) {
    $buildSettings = [IO.File]::ReadAllText($buildSettingsPath)
    $updatedSettings = [regex]::Replace($buildSettings, '(?m)^( *path: )Assets/DeathWishMovement/', '${1}Assets/DeathWish/')
    if ($updatedSettings -cne $buildSettings) {
        [IO.File]::WriteAllText($buildSettingsPath, $updatedSettings)
    }
}
$scenePath = Join-Path $destination 'Scenes/SyncTestScene.unity'
$scriptGuid = '6ae419937bd34d429b5a125a5e72f810'
$pluginSources = @{
    'DeathWish.MockClient.Core.dll' = Join-Path $repo 'mockclient/DeathWish.MockClient.Core/bin/Release/netstandard2.1/DeathWish.MockClient.Core.dll'
    'DeathWish.Protocol.dll' = Join-Path $repo 'src/DeathWish.Protocol/bin/Release/netstandard2.1/DeathWish.Protocol.dll'
}
$clips = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Resources') -Filter 'Shooter*.anim' -File
$groups = [ordered]@{
    'Settings' = @('ServerConnectionSettings.cs', 'CharacterAppearanceCatalog.cs')
    'Scripts/Match' = 'SyncTestClient.cs', 'SyncTestClient.Barriers.cs', 'ShoulderCameraSettings.cs'
    'Scripts/Characters' = 'ClipGaitAnimator.cs', 'ServerAnimationView.cs', 'ShooterAimView.cs'
    'Scripts/Combat' = 'BarrierWorldView.cs', 'BulletImpact.cs', 'CombatAudio.cs', 'RaycastFeedback.cs'
    'Scripts/UI/HUD' = 'CrosshairHitFeedback.cs', 'DamageScreenFeedback.cs', 'DamageVignetteGraphic.cs'
    'Scripts/Rendering' = 'PrototypePostProcess.cs'
    'Plugins' = $pluginSources.Keys
    'Animation/Resources' = @('ShooterAimPose.json') + @($clips.Name)
}

function Get-AssetGuid([string]$metaPath) {
    $match = [regex]::Match([IO.File]::ReadAllText($metaPath), '(?m)^guid: ([0-9a-f]{32})\s*$')
    if (!$match.Success) {
        throw "Invalid asset GUID in $metaPath"
    }
    return $match.Groups[1].Value
}

# Validate every move before changing either layout. Importer metadata belongs to the installed project.
$groupedAssets = foreach ($group in $groups.GetEnumerator()) {
    foreach ($file in $group.Value) {
        $oldRelative = $file
        if ($group.Key -eq 'Animation/Resources') {
            $oldRelative = "Resources/$file"
        }
        $oldPath = [IO.Path]::GetFullPath((Join-Path $destination $oldRelative))
        $targetPath = [IO.Path]::GetFullPath((Join-Path $destination "$($group.Key)/$file"))
        foreach ($path in $oldPath, $targetPath) {
            if (!$path.StartsWith($destination + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Asset path escaped the installation directory: $path"
            }
        }
        $source = Join-Path $PSScriptRoot $oldRelative
        if ($pluginSources.ContainsKey($file)) {
            $source = $pluginSources[$file]
        }
        foreach ($suffix in '', '.meta') {
            $oldFile = $oldPath + $suffix
            $newFile = $targetPath + $suffix
            if ((Test-Path -LiteralPath $oldFile -PathType Container) -or (Test-Path -LiteralPath $newFile -PathType Container)) {
                throw "Asset layout collision: expected file paths at $oldFile and $newFile."
            }
            if ((Test-Path -LiteralPath $oldFile) -and (Test-Path -LiteralPath $newFile)) {
                throw "Asset layout collision: both $oldFile and $newFile exist."
            }
        }
        if (Test-Path -LiteralPath ($source + '.meta')) {
            $expectedGuid = Get-AssetGuid ($source + '.meta')
            foreach ($metaPath in ($oldPath + '.meta'), ($targetPath + '.meta')) {
                if ((Test-Path -LiteralPath $metaPath) -and (Get-AssetGuid $metaPath) -ne $expectedGuid) {
                    throw "Asset layout collision: $metaPath belongs to a different asset."
                }
            }
        }
        [PSCustomObject]@{ Source = $source; Old = $oldPath; Target = $targetPath }
    }
}
if ((Test-Path -LiteralPath $scenePath) -and ![IO.File]::ReadAllText($scenePath).Contains($scriptGuid)) {
    throw 'SyncTestScene.unity already exists without this client component. Resolve the scene conflict first.'
}
$legacyPaths = @(
    (Join-Path $project 'Assets/Scripts/ConnectionTest.cs'),
    (Join-Path $destination 'MovementTest.cs')
)
foreach ($legacy in $legacyPaths) {
    if ((Test-Path -LiteralPath $legacy) -and
        ((Test-Path -LiteralPath ($legacy + '.disabled')) -or (Test-Path -LiteralPath ($legacy + '.disabled.meta')))) {
        throw "Legacy backup already exists for $legacy. Resolve it before rerunning."
    }
}
& dotnet build (Join-Path $repo 'mockclient/DeathWish.MockClient.Core') -c Release -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'Client build failed before integration files were copied. The project manifest and folder layout have already been checked.' }
New-Item -ItemType Directory -Force -Path (Join-Path $destination 'Scenes'), (Join-Path $destination 'Resources') | Out-Null
foreach ($group in $groups.Keys) {
    New-Item -ItemType Directory -Force -Path (Join-Path $destination $group) | Out-Null
}
foreach ($asset in $groupedAssets) {
    foreach ($suffix in '', '.meta') {
        if (Test-Path -LiteralPath ($asset.Old + $suffix)) {
            Move-Item -LiteralPath ($asset.Old + $suffix) -Destination ($asset.Target + $suffix)
        }
    }
    Copy-Item -LiteralPath $asset.Source -Destination $asset.Target -Force
    if ((Test-Path -LiteralPath ($asset.Source + '.meta')) -and !(Test-Path -LiteralPath ($asset.Target + '.meta'))) {
        Copy-Item -LiteralPath ($asset.Source + '.meta') -Destination ($asset.Target + '.meta')
    }
}
# Endpoint values belong to the project after the initial installation.
$settingsDirectory = Join-Path $destination 'Settings/Resources'
New-Item -ItemType Directory -Force -Path $settingsDirectory | Out-Null
foreach ($file in 'ServerConnectionSettings.asset', 'ServerConnectionSettings.asset.meta', 'CharacterAppearances.asset', 'CharacterAppearances.asset.meta') {
    $settingsFile = Join-Path $settingsDirectory $file
    if (!(Test-Path -LiteralPath $settingsFile)) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Resources/$file") -Destination $settingsFile
    }
}
# Older character catalogs referenced the FBX Prefab record instead of its root GameObject.
$appearancePath = Join-Path $settingsDirectory 'CharacterAppearances.asset'
$appearanceYaml = [IO.File]::ReadAllText($appearancePath)
$oldBobReference = 'Model: {fileID: 100100000, guid: ac6778a58ac9a6a48a9c4aa7d38c8506, type: 3}'
$bobRootReference = 'Model: {fileID: 919132149155446097, guid: ac6778a58ac9a6a48a9c4aa7d38c8506, type: 3}'
if ($appearanceYaml.Contains($oldBobReference)) {
    [IO.File]::WriteAllText($appearancePath, $appearanceYaml.Replace($oldBobReference, $bobRootReference), (New-Object System.Text.UTF8Encoding($false)))
}

# Map JSON comes from maps/<Name>/<Name>.json, the same files the server embeds. The .meta files keep asset GUIDs stable.
$mapsDestination = Join-Path $destination 'Resources/Maps'
New-Item -ItemType Directory -Force -Path $mapsDestination | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Resources/Maps.meta') -Destination (Join-Path $destination 'Resources') -Force
foreach ($map in @('PhysicsLab', 'Atrium')) {
    Copy-Item -LiteralPath (Join-Path $repo "maps/$map/$map.json") -Destination $mapsDestination -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Resources/Maps/$map.json.meta") -Destination $mapsDestination -Force
}
# Earlier installs put PhysicsLab directly in Resources. Its GUID now belongs to Resources/Maps/PhysicsLab.json.
$legacyMap = Join-Path $destination 'Resources/PhysicsLab.json'
foreach ($legacy in @($legacyMap, "$legacyMap.meta")) {
    if (Test-Path -LiteralPath $legacy) { Remove-Item -LiteralPath $legacy -Force }
}
foreach ($file in @('SyncTestWorld.shader', 'SyncTestWorld.shader.meta', 'PanoramaSky.shader', 'PanoramaSky.shader.meta', 'PrototypePost.shader', 'PrototypePost.shader.meta',
    'SkyPanorama.jpg', 'SkyPanorama.jpg.meta', 'PrototypeWall.png', 'PrototypeWall.png.meta',
    'PrototypeFloor.png', 'PrototypeFloor.png.meta', 'PrototypeSlope.png', 'PrototypeSlope.png.meta', 'ShotFeedback.shader', 'ShotFeedback.shader.meta',
    'BarrierField.shader', 'BarrierField.shader.meta',
    'CharacterMatte.mat', 'CharacterMatte.mat.meta', 'CombatFeedback.prefab', 'CombatFeedback.prefab.meta', 'IncomingDamageArc.png', 'IncomingDamageArc.png.meta',
    'HeldRifle.prefab', 'HeldRifle.prefab.meta', 'HeldRifleArt.meta')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Resources/$file") -Destination (Join-Path $destination 'Resources') -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Resources/HeldRifleArt') -Destination (Join-Path $destination 'Resources') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Resources/CombatSounds.meta') -Destination (Join-Path $destination 'Resources') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Resources/CombatSounds') -Destination (Join-Path $destination 'Resources') -Recurse -Force
# Upgrade either previously shipped scene, including a checkout with Windows newlines.
# A customized scene keeps its layout and Inspector references.
$installScene = !(Test-Path -LiteralPath $scenePath)
if (!$installScene) {
    $sceneText = [IO.File]::ReadAllText($scenePath).Replace("`r`n", "`n")
    if (!$sceneText.Contains('_shoulderCamera:')) {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($sceneText))).Replace('-', '')
        } finally {
            $sha.Dispose()
        }
        $installScene = $hash -in @('70E9DCC3D332E57016F51391E7D445709A642AE853EDA3D3A548F97AE56154D4', 'D5BB4B7D7731F549142E4247862C07426229C181496409C4208F6C8DFB872F72', 'BA1B78065CC506490DD1A7A360DA421E9D928DA399DCE909AFF21DEBBDE45C44', '13BCED15CE471E1FD294DA1810F26D31764C8DC21846C689EE2D8D4C188D44DA')
        if (!$installScene) {
            Write-Warning 'Custom scene preserved. Merge the camera position inputs and HUD from the supplied scene and wire their SyncTestClient references.'
        }
    }
}
if ($installScene) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Scenes/SyncTestScene.unity') -Destination $scenePath
}
if (!(Test-Path -LiteralPath ($scenePath + '.meta'))) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Scenes/SyncTestScene.unity.meta') -Destination ($scenePath + '.meta')
}
foreach ($legacy in $legacyPaths) {
    $backup = $legacy + '.disabled'
    # Verify absolute file paths before moving the old auto-start scripts and their metadata.
    if (!$legacy.StartsWith($project + [IO.Path]::DirectorySeparatorChar) -or !$backup.StartsWith($project + [IO.Path]::DirectorySeparatorChar)) {
        throw 'Legacy script path escaped the project.'
    }
    if (Test-Path -LiteralPath $legacy) {
        Move-Item -LiteralPath $legacy -Destination $backup
        if (Test-Path -LiteralPath ($legacy + '.meta')) {
            Move-Item -LiteralPath ($legacy + '.meta') -Destination ($backup + '.meta')
        }
    }
}
if ($null -eq $existingUiVersion -or $existingPhysicsVersion -ne '1.0.0' -or $existingAnimationVersion -ne '1.0.0' -or $existingAudioVersion -ne '1.0.0') {
    $manifest.dependencies | Add-Member -NotePropertyName $package.name -NotePropertyValue $package.version -Force
    $manifest.dependencies | Add-Member -NotePropertyName 'com.unity.modules.physics' -NotePropertyValue '1.0.0' -Force
    $manifest.dependencies | Add-Member -NotePropertyName 'com.unity.modules.animation' -NotePropertyValue '1.0.0' -Force
    $manifest.dependencies | Add-Member -NotePropertyName 'com.unity.modules.audio' -NotePropertyValue '1.0.0' -Force
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 100), (New-Object System.Text.UTF8Encoding($false)))
}
Write-Host 'Installed. Open Assets/DeathWish/Scenes/SyncTestScene.unity. Canvas is already in the scene.'
Write-Host 'Enter Play mode, Connect and join, then Capture input. Use WASD and mouse look in the third-person Game view.'
