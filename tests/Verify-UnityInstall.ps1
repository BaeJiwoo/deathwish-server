[CmdletBinding()]
param([string]$UnityEditorRoot = 'C:/Program Files/Unity/Hub/Editor/6000.3.11f1/Editor')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$fixture = Join-Path $PSScriptRoot ('DeathWish.UnityCompileChecks/bin/InstallerRegression-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path "$fixture/ProjectSettings", "$fixture/Packages", "$fixture/Assets/Scripts" | Out-Null
$utf8WithoutBom = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText("$fixture/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.3.11f1`n", $utf8WithoutBom)
[IO.File]::WriteAllText("$fixture/ProjectSettings/ProjectSettings.asset", "activeInputHandler: 0`n", $utf8WithoutBom)
$manifestPath = "$fixture/Packages/manifest.json"
$manifestText = '{"dependencies":{"com.unity.modules.imgui":"1.0.0"},"scopedRegistries":[]}'
[IO.File]::WriteAllText($manifestPath, $manifestText, (New-Object System.Text.UTF8Encoding($true)))
[IO.File]::WriteAllText("$fixture/Assets/Scripts/ConnectionTest.cs", '// preserved legacy source', $utf8WithoutBom)
New-Item -ItemType Directory -Force -Path "$fixture/Assets/DeathWishMovement" | Out-Null
[IO.File]::WriteAllText("$fixture/Assets/DeathWishMovement/MovementTest.cs", '// preserved old movement source', $utf8WithoutBom)
[IO.File]::WriteAllText("$fixture/Assets/DeathWishMovement/MovementTest.cs.meta", "fileFormatVersion: 2`nguid: f034c0e6460181141894370aa75a5db3`n", $utf8WithoutBom)

function Assert-Manifest {
    $bytes = [IO.File]::ReadAllBytes($manifestPath)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw 'UTF-8 BOM remains in manifest.'
    }
    $manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    if ($null -eq $manifest.PSObject.Properties['scopedRegistries']) { throw 'Unrelated manifest settings lost.' }
    if ($manifest.dependencies.'com.unity.modules.imgui' -ne '1.0.0') { throw 'Existing dependency changed.' }
    if ($null -ne $manifest.dependencies.PSObject.Properties['com.unity.modules.inputlegacy']) {
        throw 'Invalid legacy input package reference remains.'
    }
}

& (Join-Path $repo 'integrations/Unity/Repair-Manifest.ps1') -UnityProject $fixture
Assert-Manifest
if ([IO.File]::ReadAllText($manifestPath) -cne $manifestText) { throw 'BOM repair changed the JSON body.' }

# Reproduce both opening blockers, and check repair without a build or reinstall.
$brokenManifestText = '{"dependencies":{"com.unity.modules.imgui":"1.0.0","com.unity.modules.inputlegacy":"1.0.0"},"scopedRegistries":[]}'
[IO.File]::WriteAllText($manifestPath, $brokenManifestText, (New-Object System.Text.UTF8Encoding($true)))
& (Join-Path $repo 'integrations/Unity/Repair-Manifest.ps1') -UnityProject $fixture
Assert-Manifest
$repairedManifestText = [IO.File]::ReadAllText($manifestPath)
& (Join-Path $repo 'integrations/Unity/Repair-Manifest.ps1') -UnityProject $fixture
if ([IO.File]::ReadAllText($manifestPath) -cne $repairedManifestText) { throw 'Repeated repair changed valid JSON.' }

# Other JSON corruption must fail without changing the file.
$malformedManifestText = '{"dependencies":'
[IO.File]::WriteAllText($manifestPath, $malformedManifestText, $utf8WithoutBom)
$hasRejectedMalformedJson = $false
try {
    & (Join-Path $repo 'integrations/Unity/Repair-Manifest.ps1') -UnityProject $fixture
} catch {
    $hasRejectedMalformedJson = $true
}
if (!$hasRejectedMalformedJson) { throw 'Malformed JSON was accepted.' }
if ([IO.File]::ReadAllText($manifestPath) -cne $malformedManifestText) { throw 'Malformed JSON was overwritten.' }

# Reproduce an upgrade from the broken installer, then verify a repeated install stays safe.
[IO.File]::WriteAllText($manifestPath, $brokenManifestText, (New-Object System.Text.UTF8Encoding($true)))
$legacyRoot = Join-Path $fixture 'Assets/DeathWishMovement'
$assetsRoot = Join-Path $fixture 'Assets/DeathWish'
$rootMetadata = "fileFormatVersion: 2`nguid: $([Guid]::NewGuid().ToString('N'))`nfolderAsset: yes`n"
[IO.File]::WriteAllText("$legacyRoot.meta", $rootMetadata, $utf8WithoutBom)
$buildSettingsPath = Join-Path $fixture 'ProjectSettings/EditorBuildSettings.asset'
$legacySceneEntry = "  - enabled: 1`n    path: Assets/DeathWishMovement/Scenes/SyncTestScene.unity`n    guid: 901ba2abfedc4e7ab630e5e612429547`n"
[IO.File]::WriteAllText($buildSettingsPath, $legacySceneEntry, $utf8WithoutBom)
$sourceRoot = Join-Path $repo 'integrations/Unity'
$scriptFolders = @{
    'Settings' = @('ServerConnectionSettings.cs', 'CharacterAppearanceCatalog.cs')
    'Scripts/Match' = 'SyncTestClient.cs', 'SyncTestClient.Barriers.cs', 'ShoulderCameraSettings.cs'
    'Scripts/Combat' = 'BulletImpact.cs', 'CombatAudio.cs', 'BarrierWorldView.cs', 'RaycastFeedback.cs'
    'Scripts/Characters' = 'ClipGaitAnimator.cs', 'ServerAnimationView.cs', 'ShooterAimView.cs'
    'Scripts/UI/HUD' = 'CrosshairHitFeedback.cs', 'DamageScreenFeedback.cs', 'DamageVignetteGraphic.cs'
    'Scripts/Rendering' = 'PrototypePostProcess.cs'
}
$newPathByOldPath = @{}
foreach ($folder in $scriptFolders.Keys) {
    foreach ($file in $scriptFolders[$folder]) {
        $newPathByOldPath[$file] = "$folder/$file"
    }
}
$clips = @('ShooterStand', 'ShooterCrouchIdle') + @(foreach ($group in 'ShooterWalk', 'ShooterRun', 'ShooterCrouchWalk', 'ShooterSprint') {
    foreach ($direction in '', 'ForwardRight', 'Right', 'BackwardRight', 'Backward', 'BackwardLeft', 'Left', 'ForwardLeft') {
        $group + $direction
    }
})
foreach ($file in @('ShooterAimPose.json') + @($clips | ForEach-Object { "$_.anim" })) {
    $newPathByOldPath["Resources/$file"] = "Animation/Resources/$file"
}
$pluginSources = @{
    'DeathWish.MockClient.Core.dll' = Join-Path $repo 'mockclient/DeathWish.MockClient.Core/bin/Release/netstandard2.1/DeathWish.MockClient.Core.dll'
    'DeathWish.Protocol.dll' = Join-Path $repo 'src/DeathWish.Protocol/bin/Release/netstandard2.1/DeathWish.Protocol.dll'
}
$pluginMetadata = @{}
foreach ($dll in $pluginSources.Keys) {
    $newPathByOldPath[$dll] = "Plugins/$dll"
    $pluginMetadata[$dll] = "fileFormatVersion: 2`nguid: $([Guid]::NewGuid().ToString('N'))`nPluginImporter:`n  userData: existing import settings`n"
}

# Seed previous versions of a script, a clip, and both DLLs. Other assets exercise a fresh install.
New-Item -ItemType Directory -Force -Path (Join-Path $legacyRoot 'Resources') | Out-Null
foreach ($relative in 'BulletImpact.cs', 'Resources/ShooterWalk.anim') {
    [IO.File]::WriteAllText((Join-Path $legacyRoot $relative), 'previously installed version', $utf8WithoutBom)
    Copy-Item -LiteralPath (Join-Path $sourceRoot "$relative.meta") -Destination (Join-Path $legacyRoot "$relative.meta")
}
$customClip = 'Resources/ShooterWalk.anim'
$clipMeta = Join-Path $legacyRoot "$customClip.meta"
$clipSettings = [IO.File]::ReadAllText($clipMeta).Replace('  userData:', '  userData: existing animation settings')
[IO.File]::WriteAllText($clipMeta, $clipSettings, $utf8WithoutBom)
foreach ($dll in $pluginSources.Keys) {
    [IO.File]::WriteAllText((Join-Path $legacyRoot $dll), 'old DLL', $utf8WithoutBom)
    [IO.File]::WriteAllText((Join-Path $legacyRoot "$dll.meta"), $pluginMetadata[$dll], $utf8WithoutBom)
}
for ($attempt = 0; $attempt -lt 2; $attempt++) {
    & (Join-Path $repo 'integrations/Unity/Install.ps1') -UnityProject $fixture -UnityEditorRoot $UnityEditorRoot
    Assert-Manifest
    if (Test-Path -LiteralPath $legacyRoot) { throw 'Legacy asset root was duplicated.' }
    $appearancePath = Join-Path $assetsRoot 'Settings/Resources/CharacterAppearances.asset'
    $appearanceTemplate = Join-Path $sourceRoot 'Resources/CharacterAppearances.asset'
    if ((Get-FileHash "$appearancePath.meta").Hash -ne (Get-FileHash "$appearanceTemplate.meta").Hash) {
        throw 'Character appearance GUID changed.'
    }
    if ($attempt -eq 0) {
        if ((Get-FileHash $appearancePath).Hash -ne (Get-FileHash $appearanceTemplate).Hash) {
            throw 'Fresh install did not seed the appearance template.'
        }
        $rootReference = 'Model: {fileID: 919132149155446097, guid: ac6778a58ac9a6a48a9c4aa7d38c8506, type: 3}'
        $brokenReference = 'Model: {fileID: 100100000, guid: ac6778a58ac9a6a48a9c4aa7d38c8506, type: 3}'
        $customAppearance = [IO.File]::ReadAllText($appearancePath).Replace('DisplayName: EMBER', 'DisplayName: CUSTOM')
        if (!$customAppearance.Contains($rootReference) -or !$customAppearance.Contains('DisplayName: CUSTOM')) {
            throw 'Expected the Bob root and a customized character in the fixture.'
        }
        [IO.File]::WriteAllText($appearancePath, $customAppearance.Replace($rootReference, $brokenReference), $utf8WithoutBom)
    } elseif ([IO.File]::ReadAllText($appearancePath) -cne $customAppearance) {
        throw 'Upgrade did not repair the Bob model references while retaining custom entries.'
    }
    $endpointAsset = Join-Path $assetsRoot 'Settings/Resources/ServerConnectionSettings.asset'
    $template = Join-Path $sourceRoot 'Resources/ServerConnectionSettings.asset'
    if ((Get-FileHash "$endpointAsset.meta").Hash -ne (Get-FileHash "$template.meta").Hash) {
        throw 'Endpoint asset metadata was not installed.'
    }
    if ($attempt -eq 0) {
        if ((Get-FileHash $endpointAsset).Hash -ne (Get-FileHash $template).Hash) { throw 'Endpoint template mismatch.' }
        $customEndpoint = [IO.File]::ReadAllText($endpointAsset).Replace('_port: 17779', '_port: 19420')
        if (!$customEndpoint.Contains('_port: 19420')) { throw 'Missing editable port in endpoint template.' }
        [IO.File]::WriteAllText($endpointAsset, $customEndpoint, $utf8WithoutBom)
    } elseif ([IO.File]::ReadAllText($endpointAsset) -cne $customEndpoint) {
        throw 'Repeat install changed the configured endpoint.'
    }
    if ([IO.File]::ReadAllText("$assetsRoot.meta") -cne $rootMetadata) { throw 'Project folder GUID changed.' }
    if ([IO.File]::ReadAllText($buildSettingsPath) -cne $legacySceneEntry.Replace('DeathWishMovement/', 'DeathWish/')) {
        throw 'Build scene migration changed its GUID or left a stale path.'
    }
    if (Test-Path -LiteralPath "$fixture/Assets/Scripts/ConnectionTest.cs") { throw 'Old auto-start script remains active.' }
    if ([IO.File]::ReadAllText("$fixture/Assets/Scripts/ConnectionTest.cs.disabled") -cne '// preserved legacy source') {
        throw 'Legacy source backup changed.'
    }
    if (Test-Path -LiteralPath "$assetsRoot/MovementTest.cs") { throw 'Old movement auto-start script remains active.' }
    if ([IO.File]::ReadAllText("$assetsRoot/MovementTest.cs.disabled") -cne '// preserved old movement source') {
        throw 'Old movement source backup changed.'
    }
    if (!(Test-Path -LiteralPath "$assetsRoot/MovementTest.cs.disabled.meta")) { throw 'Old movement metadata not preserved.' }
    $manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    if ($manifest.dependencies.'com.unity.modules.animation' -ne '1.0.0') { throw 'Animator module missing.' }
    if ($manifest.dependencies.'com.unity.modules.audio' -ne '1.0.0') { throw 'Hit feedback audio module missing.' }
    if ($manifest.dependencies.'com.unity.ugui' -ne '2.0.0') { throw 'Supported Canvas package missing.' }
    $artFiles = (Get-ChildItem (Join-Path $repo 'integrations/Unity/Resources/HeldRifleArt') -File -Recurse) | ForEach-Object {
        $_.FullName.Substring((Join-Path $repo 'integrations/Unity').Length + 1)
    }
    foreach ($relative in @('Scenes/SyncTestScene.unity.meta',
        'Resources/CombatSounds.meta', 'Resources/CombatSounds/Rifle.wav', 'Resources/CombatSounds/Rifle.wav.meta',
        'Resources/CombatSounds/Step1.wav', 'Resources/CombatSounds/Step1.wav.meta',
        'Resources/CombatSounds/Step2.wav', 'Resources/CombatSounds/Step2.wav.meta',
        'Resources/CombatSounds/Step3.wav', 'Resources/CombatSounds/Step3.wav.meta',
        'Resources/CharacterMatte.mat', 'Resources/CharacterMatte.mat.meta',
        'Resources/CombatFeedback.prefab', 'Resources/CombatFeedback.prefab.meta',
        'Resources/IncomingDamageArc.png', 'Resources/IncomingDamageArc.png.meta',
        'Resources/HeldRifle.prefab', 'Resources/HeldRifle.prefab.meta', 'Resources/HeldRifleArt.meta',
        'Resources/ShotFeedback.shader', 'Resources/ShotFeedback.shader.meta',
        'Resources/BarrierField.shader', 'Resources/BarrierField.shader.meta',
        'Resources/SyncTestWorld.shader', 'Resources/SyncTestWorld.shader.meta',
        'Resources/PanoramaSky.shader', 'Resources/PanoramaSky.shader.meta', 'Resources/PrototypePost.shader', 'Resources/PrototypePost.shader.meta',
        'Resources/SkyPanorama.jpg', 'Resources/SkyPanorama.jpg.meta',
        'Resources/PrototypeWall.png', 'Resources/PrototypeWall.png.meta', 'Resources/PrototypeFloor.png', 'Resources/PrototypeFloor.png.meta',
        'Resources/PrototypeSlope.png', 'Resources/PrototypeSlope.png.meta',
        'Resources/Maps.meta', 'Resources/Maps/PhysicsLab.json.meta', 'Resources/Maps/Atrium.json.meta') + $artFiles) {
        $sourceHash = (Get-FileHash (Join-Path $repo "integrations/Unity/$relative")).Hash
        $installedHash = (Get-FileHash "$assetsRoot/$relative").Hash
        if ($sourceHash -ne $installedHash) { throw "Installed content mismatch: $relative" }
    }
    foreach ($old in $newPathByOldPath.Keys) {
        $target = Join-Path $assetsRoot $newPathByOldPath[$old]
        $source = Join-Path $sourceRoot $old
        foreach ($suffix in '', '.meta') {
            if (Test-Path -LiteralPath (Join-Path $assetsRoot ($old + $suffix))) { throw "Duplicate legacy asset: $old$suffix" }
        }
        if ($pluginSources.ContainsKey($old)) {
            $source = $pluginSources[$old]
            if ([IO.File]::ReadAllText("$target.meta") -cne $pluginMetadata[$old]) { throw "Plugin import settings changed: $old" }
        } elseif ($old -eq $customClip) {
            if ([IO.File]::ReadAllText("$target.meta") -cne $clipSettings) { throw "Animation import settings changed: $old" }
        } elseif ((Get-FileHash -LiteralPath "$source.meta").Hash -ne (Get-FileHash -LiteralPath "$target.meta").Hash) {
            throw "Installed GUID or metadata changed: $old"
        }
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) { throw "Installed content mismatch: $target" }
    }
    foreach ($map in @('PhysicsLab', 'Atrium')) {
        $sourceHash = (Get-FileHash (Join-Path $repo "maps/$map/$map.json")).Hash
        $installedHash = (Get-FileHash "$assetsRoot/Resources/Maps/$map.json").Hash
        if ($sourceHash -ne $installedHash) { throw "Installed map mismatch: $map" }
    }
    if (Test-Path -LiteralPath "$assetsRoot/Resources/PhysicsLab.json") { throw 'Legacy PhysicsLab resource remains.' }
    $installedScenePath = "$assetsRoot/Scenes/SyncTestScene.unity"
    if ($attempt -eq 0) {
        $sceneSource = [IO.File]::ReadAllText((Join-Path $repo 'integrations/Unity/Scenes/SyncTestScene.unity'))
        if ([IO.File]::ReadAllText($installedScenePath) -cne $sceneSource) { throw 'Scene installation changed the template.' }
        [IO.File]::AppendAllText($installedScenePath, "`n# User layout customization retained.`n", $utf8WithoutBom)
        $customizedScene = [IO.File]::ReadAllText($installedScenePath)
    } elseif ([IO.File]::ReadAllText($installedScenePath) -cne $customizedScene) {
        throw 'Repeated install overwrote the customized scene.'
    }
}

# A duplicate asset or unrelated destination GUID must be reported before any install can overwrite it.
$oldScript = Join-Path $assetsRoot 'BulletImpact.cs'
$newScript = Join-Path $assetsRoot 'Scripts/Combat/BulletImpact.cs'
$newHash = (Get-FileHash -LiteralPath $newScript).Hash
[IO.File]::WriteAllText($oldScript, 'independent user file', $utf8WithoutBom)
function Assert-LayoutCollision {
    try {
        & (Join-Path $sourceRoot 'Install.ps1') -UnityProject $fixture -UnityEditorRoot $UnityEditorRoot
    } catch {
        if ($_.Exception.Message -like 'Asset layout collision:*') { return }
        throw
    }
    throw 'Installer accepted an asset layout collision.'
}
Assert-LayoutCollision
if ([IO.File]::ReadAllText($oldScript) -cne 'independent user file' -or (Get-FileHash -LiteralPath $newScript).Hash -ne $newHash) {
    throw 'A path collision changed an asset.'
}
Remove-Item -LiteralPath $oldScript
$newMeta = "$newScript.meta"
$originalMeta = [IO.File]::ReadAllBytes($newMeta)
$conflictMeta = "fileFormatVersion: 2`nguid: $([Guid]::NewGuid().ToString('N'))`n"
[IO.File]::WriteAllText($newMeta, $conflictMeta, $utf8WithoutBom)
Assert-LayoutCollision
if ([IO.File]::ReadAllText($newMeta) -cne $conflictMeta) { throw 'Unrelated GUID was overwritten.' }
[IO.File]::WriteAllBytes($newMeta, $originalMeta)
$manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
foreach ($dependency in $manifest.dependencies.PSObject.Properties) {
    $packagePath = Join-Path $UnityEditorRoot "Data/Resources/PackageManager/BuiltInPackages/$($dependency.Name)/package.json"
    if (!(Test-Path -LiteralPath $packagePath)) { throw "Unity does not provide fixture dependency: $($dependency.Name)" }
    $package = [IO.File]::ReadAllText($packagePath) | ConvertFrom-Json
    if ($package.name -ne $dependency.Name -or $package.version -ne $dependency.Value) {
        throw "Fixture dependency does not match installed Unity: $($dependency.Name)"
    }
}
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'DeathWish.UnityCompileChecks/bin/latest-installer-fixture.txt'), $fixture, $utf8WithoutBom)
Write-Host "PASS PowerShell $($PSVersionTable.PSVersion): manifest repair, customized scene preservation, grouped assets, legacy migration, importer GUIDs/settings, collision detection and package compatibility."
