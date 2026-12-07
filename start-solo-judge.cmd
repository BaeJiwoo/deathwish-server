@echo off
setlocal
cd /d "%~dp0"
set "player=%~dp0.local\solo-judge-client\deathwish-client.exe"
if not "%~1"=="" set "player=%~f1"
if exist "%player%" goto play
if not "%~1"=="" goto missing
set "project=%~dp0..\deathwish-client"
for /f "usebackq tokens=1,2" %%A in ("%project%\ProjectSettings\ProjectVersion.txt") do if "%%A"=="m_EditorVersion:" set "version=%%B"
set "editor=%ProgramFiles%\Unity\Hub\Editor\%version%\Editor\Unity.exe"
if not exist "%editor%" goto missing
"%editor%" -batchmode -quit -projectPath "%project%" -buildTarget Win64 -executeMethod DeathWish.Client.Editor.PracticePlayerBuild.BuildWindows -practicePlayerOutput "%player%" -logFile "%TEMP%\DeathWish-Judge-Build.log"
if errorlevel 1 goto missing
:play
set DOTNET_CLI_TELEMETRY_OPTOUT=1
echo Select 3v3 team match and a character. Close the game to stop the local session.
dotnet run --project tests\DeathWish.ConnectionTests -c Release -- --solo-judge "%player%"
if errorlevel 1 pause
exit /b %errorlevel%
:missing
echo Build the current Windows player and pass its path to this launcher. See %TEMP%\DeathWish-Judge-Build.log for batch build errors.
pause
exit /b 1

