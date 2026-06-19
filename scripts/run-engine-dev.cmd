@echo off
REM ============================================================================
REM  Runs the engine in a console window for development (no service install).
REM  RIGHT-CLICK -> "Run as administrator" (ETW + WinDivert need elevation).
REM ============================================================================
setlocal

set "EXE=%~dp0..\src\ZLimiter.Service\bin\Debug\net8.0-windows\ZLimiter.Service.exe"
if not exist "%EXE%" set "EXE=%~dp0..\src\ZLimiter.Service\bin\Release\net8.0-windows\ZLimiter.Service.exe"

if not exist "%EXE%" (
    echo Build the solution first: dotnet build
    pause
    exit /b 1
)

echo Starting ZLimiter engine (console)...
"%EXE%"
