@echo off
REM ============================================================================
REM  Stops and removes the ZLimiterService Windows Service.
REM  RIGHT-CLICK -> "Run as administrator".
REM ============================================================================
setlocal

net session >nul 2>&1
if %errorlevel% neq 0 (
    echo This script must be run as Administrator.
    pause
    exit /b 1
)

echo Stopping service...
sc stop ZLimiterService

echo Removing service...
sc delete ZLimiterService

echo.
echo ZLimiterService removed.
pause
