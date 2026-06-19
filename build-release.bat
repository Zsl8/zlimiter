@echo off
REM ============================================================================
REM  ZLimiter - ONE-CLICK release builder.
REM
REM  Double-click this file. It will:
REM    1. Ask for administrator rights (needed to install build tools).
REM    2. Auto-install the .NET 8 SDK, Inno Setup, and WinDivert if missing.
REM    3. Build a self-contained Release and compile the installer.
REM
REM  Final output:  dist\ZLimiterSetup.exe
REM
REM  You do NOT need to install anything yourself first.
REM ============================================================================
setlocal

REM --- Self-elevate so tool installation works ---
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting administrator privileges...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

echo Running ZLimiter release build...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-release.ps1"
set "RC=%errorlevel%"

echo.
if "%RC%"=="0" (
    echo Build finished. The installer is in the dist\ folder.
) else (
    echo Build failed. See the messages above.
)
echo.
pause
endlocal
