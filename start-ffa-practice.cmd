@echo off
setlocal
set "practiceRoot=%~dp0"
set "practiceHostDir=%practiceRoot%.local\ffa-practice-host"
set "practiceHost=%practiceHostDir%\DeathWish.PracticeHost.exe"
set "practicePlayer=%~1"
if not defined practicePlayer set "practicePlayer=%practiceRoot%.local\ffa-practice-client\deathwish-client.exe"
if not exist "%practicePlayer%" (
    echo Cannot find the FFA Unity build at "%practicePlayer%".
    echo Pass its full executable path as the first argument to this launcher.
    pause
    exit /b 1
)

if exist "%practiceHost%" goto launch
dotnet publish "%practiceRoot%tools\DeathWish.PracticeHost\DeathWish.PracticeHost.csproj" -c Release -o "%practiceHostDir%" --nologo -m:1 -p:NuGetAudit=false
if errorlevel 1 (
    pause
    exit /b 1
)
:launch
start "" "%practiceHost%" --play "%practicePlayer%"
