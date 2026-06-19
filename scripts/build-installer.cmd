@echo off
REM ============================================================================
REM  Builds the final single-file installer:  dist\ZLimiterSetup-<version>.exe
REM
REM  Steps:
REM    1. Self-contained publish (scripts\publish.cmd)
REM    2. Compile the Inno Setup script with ISCC.exe
REM
REM  Prerequisites:
REM    * .NET 8 SDK         (https://dotnet.microsoft.com/download)
REM    * Inno Setup 6       (https://jrsoftware.org/isdl.php)
REM    * WinDivert 2.2 files in native\  (see native\PUT_WINDIVERT_FILES_HERE.txt)
REM ============================================================================
setlocal
set "ROOT=%~dp0.."
pushd "%ROOT%"

echo.
echo ===========================================================
echo  ZLimiter installer build
echo ===========================================================

REM --- 1. Publish -------------------------------------------------------------
call "%~dp0publish.cmd"
if errorlevel 1 (
    echo Publish step failed. Aborting.
    goto :fail
)

REM --- 2. Locate the Inno Setup compiler --------------------------------------
set "ISCC="
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe"      set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
REM Fall back to PATH (e.g., installed via winget/choco).
if "%ISCC%"=="" (
    where iscc >nul 2>&1 && set "ISCC=iscc"
)

if "%ISCC%"=="" (
    echo.
    echo *** Inno Setup 6 not found. ***
    echo Install it from https://jrsoftware.org/isdl.php  (or: winget install JRSoftware.InnoSetup)
    echo Then re-run this script.
    goto :fail
)

REM --- 3. Compile the installer -----------------------------------------------
echo.
echo === Compiling installer with Inno Setup ===
if not exist "dist" mkdir "dist"
"%ISCC%" "installer\zlimiter.iss"
if errorlevel 1 goto :fail

echo.
echo ===========================================================
echo  DONE. Installer is in:  %ROOT%\dist
echo ===========================================================
dir /b "dist\*.exe"
popd
endlocal
exit /b 0

:fail
echo.
echo *** Installer build FAILED. ***
popd
endlocal
exit /b 1
