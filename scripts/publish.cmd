@echo off
REM ============================================================================
REM  Publishes ZLimiter as a SELF-CONTAINED x64 build (bundles the .NET runtime,
REM  so end users never install .NET). The UI and Service are published into the
REM  SAME folder so they share one copy of the runtime.
REM
REM  Output: publish\app\   (consumed by the installer)
REM ============================================================================
setlocal
set "ROOT=%~dp0.."
pushd "%ROOT%"

set "OUT=publish\app"
set "CFG=Release"
set "RID=win-x64"

echo.
echo === Cleaning %OUT% ===
if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%"

echo.
echo === Publishing background service (self-contained %RID%) ===
dotnet publish "src\ZLimiter.Service\ZLimiter.Service.csproj" ^
    -c %CFG% -r %RID% --self-contained true ^
    -p:PublishSingleFile=false -p:DebugType=none ^
    -o "%OUT%"
if errorlevel 1 goto :fail

echo.
echo === Publishing desktop UI (self-contained %RID%) ===
dotnet publish "src\ZLimiter.UI\ZLimiter.UI.csproj" ^
    -c %CFG% -r %RID% --self-contained true ^
    -p:PublishSingleFile=false -p:DebugType=none ^
    -o "%OUT%"
if errorlevel 1 goto :fail

echo.
echo === Ensuring WinDivert native files are present ===
if exist "native\WinDivert.dll"   copy /y "native\WinDivert.dll"   "%OUT%\" >nul
if exist "native\WinDivert64.sys" copy /y "native\WinDivert64.sys" "%OUT%\" >nul
if exist "native\WinDivert64.cat" copy /y "native\WinDivert64.cat" "%OUT%\" >nul
REM Remove the placeholder note if it got copied.
if exist "%OUT%\PUT_WINDIVERT_FILES_HERE.txt" del /q "%OUT%\PUT_WINDIVERT_FILES_HERE.txt"

if not exist "%OUT%\WinDivert.dll" (
    echo.
    echo  *** WARNING: WinDivert.dll is missing from %OUT% ***
    echo  The app will install and MONITOR traffic, but LIMITING will be disabled
    echo  until you add WinDivert.dll + WinDivert64.sys to the native\ folder and
    echo  re-run this script. See native\PUT_WINDIVERT_FILES_HERE.txt.
    echo.
)

echo.
echo === Publish complete: %ROOT%\%OUT% ===
popd
endlocal
exit /b 0

:fail
echo.
echo *** Publish FAILED. Make sure the .NET 8 SDK is installed and on PATH. ***
popd
endlocal
exit /b 1
