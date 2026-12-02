@echo off
setlocal
set "practiceRoot=%~dp0"
set "practiceHostDir=%practiceRoot%.local\ffa-practice-host"
set "practiceHost=%practiceHostDir%\DeathWish.PracticeHost.exe"
if not "%~1"=="" (
    set "practicePlayer=%~f1"
    goto validate
)
set "practicePlayer=%practiceRoot%.local\ffa-menu-client\deathwish-client.exe"
if exist "%practicePlayer%" goto validate

set "practiceProject=%practiceRoot%..\deathwish-client"
if not exist "%practiceProject%\Assets\Editor\PracticePlayerBuild.cs" (
    echo The default player is missing. Pass a compatible Windows player exe as the first argument, or place the deathwish-client checkout beside deathwish-server.
    pause
    exit /b 1
)
for /f "usebackq tokens=1,2" %%A in ("%practiceProject%\ProjectSettings\ProjectVersion.txt") do if "%%A"=="m_EditorVersion:" set "practiceVersion=%%B"
set "practiceUnity=%DEATHWISH_UNITY_EDITOR%"
if not defined practiceUnity set "practiceUnity=%ProgramFiles%\Unity\Hub\Editor\%practiceVersion%\Editor\Unity.exe"
if not exist "%practiceUnity%" (
    echo Set DEATHWISH_UNITY_EDITOR to the full Unity %practiceVersion% Editor executable path, or pass a built player to this launcher.
    pause
    exit /b 1
)
if not exist "%practiceRoot%.local" mkdir "%practiceRoot%.local"
echo Building the main-menu Windows player. The first build may take several minutes.
"%practiceUnity%" -batchmode -quit -projectPath "%practiceProject%" -buildTarget Win64 -executeMethod DeathWish.Client.Editor.PracticePlayerBuild.BuildWindows -practicePlayerOutput "%practicePlayer%" -logFile "%practiceRoot%.local\ffa-menu-client-build.log"
if errorlevel 1 (
    echo Unity build failed. See "%practiceRoot%.local\ffa-menu-client-build.log".
    echo If the project is open, use Tools / DeathWish / Build Windows Practice Client in Unity and then rerun this launcher.
    pause
    exit /b 1
)

:validate
if not exist "%practicePlayer%" (
    echo Cannot find the FFA Unity build at "%practicePlayer%".
    pause
    exit /b 1
)

dotnet publish "%practiceRoot%tools\DeathWish.PracticeHost\DeathWish.PracticeHost.csproj" -c Release -o "%practiceHostDir%" --nologo -m:1 -p:NuGetAudit=false
if errorlevel 1 (
    echo Close any running practice host before updating and trying again.
    pause
    exit /b 1
)
start "" "%practiceHost%" --play "%practicePlayer%"
