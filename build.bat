@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

rem Look for dotnet: first %WATTED_TOOLS%\dotnet (tools folder from build.ps1), then PATH
set "DOTNET=dotnet"
if defined WATTED_TOOLS if exist "%WATTED_TOOLS%\dotnet\dotnet.exe" set "DOTNET=%WATTED_TOOLS%\dotnet\dotnet.exe"

"%DOTNET%" --list-sdks 2>nul | findstr /b "8. 9. 10." >nul
if errorlevel 1 (
    echo [!] .NET SDK 8 or newer was not found.
    echo     Install it and run this file again.
    pause
    exit /b 1
)

echo Building Watted (Release, win-x64, single .exe)...
"%DOTNET%" publish Watted.csproj -c Release -o publish -nologo > build.log 2>&1
set ERR=%ERRORLEVEL%
type build.log

echo.
if %ERR% neq 0 (
    echo [X] Build FAILED - see build.log
) else (
    echo [OK] Done: %~dp0publish\Watted.exe
)
if not "%1"=="/nopause" pause
exit /b %ERR%
