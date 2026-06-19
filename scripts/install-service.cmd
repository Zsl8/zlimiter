@echo off
REM ============================================================================
REM  Installs ZLimiter.Service as a Windows Service (auto-start).
REM  RIGHT-CLICK -> "Run as administrator".
REM
REM  Usage: install-service.cmd  [path-to-ZLimiter.Service.exe]
REM  If no path is given, it looks for a Release build next to this script.
REM ============================================================================
setlocal

net session >nul 2>&1
if %errorlevel% neq 0 (
    echo This script must be run as Administrator.
    pause
    exit /b 1
)

set "EXE=%~1"
if "%EXE%"=="" set "EXE=%~dp0..\src\ZLimiter.Service\bin\Release\net8.0-windows\ZLimiter.Service.exe"

if not exist "%EXE%" (
    echo Could not find the service executable:
    echo   %EXE%
    echo Build the solution first ^(dotnet build -c Release^) or pass the path as an argument.
    pause
    exit /b 1
)

echo Installing service "ZLimiterService"...
sc create ZLimiterService binPath= "\"%EXE%\"" start= auto DisplayName= "ZLimiter Network Engine"
sc description ZLimiterService "Per-application network monitoring and bandwidth limiting engine for ZLimiter."
sc start ZLimiterService

echo.
echo Done. The engine now runs in the background and starts with Windows.
pause
