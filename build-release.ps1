<#
============================================================================
 ZLimiter - one-shot release builder (self-bootstrapping, DEVELOPER tool)

 Produces:  dist\ZLimiterSetup.exe   (the installer end users download)

 This script is a DEVELOPER convenience. End users never run it - they only
 download dist\ZLimiterSetup.exe from GitHub Releases and run that.

 It installs its own build tooling locally, so a developer machine needs
 nothing pre-installed:
    * .NET 8 SDK    (winget -> else Microsoft's dotnet-install.ps1, per-user)
    * Inno Setup 6  (downloaded and installed PORTABLE into .\tools\innosetup)
    * WinDivert 2.2 (downloaded from the official GitHub release into .\native)

 Then it does a SELF-CONTAINED publish (bundles the .NET runtime so end users
 need no .NET) and compiles the installer.

 Run via build-release.bat, or directly:
    powershell -ExecutionPolicy Bypass -File build-release.ps1

 NOTE: Pure ASCII on purpose. Windows PowerShell 5.1 reads BOM-less scripts
 using the system code page; non-ASCII here can corrupt parsing.
============================================================================
#>

[CmdletBinding()]
param(
    [string]$Configuration    = "Release",
    [string]$Rid              = "win-x64",
    [string]$WinDivertVersion = "2.2.2"
)

$ErrorActionPreference = "Stop"

# Windows PowerShell 5.1 may not negotiate TLS 1.2 by default, which breaks
# HTTPS downloads from github.com / jrsoftware.org / dot.net. Force it on.
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
} catch { }

$root = $PSScriptRoot
if (-not $root) { $root = (Get-Location).Path }
Set-Location $root

function Write-Step($msg) { Write-Host "`n=== $msg ===" -ForegroundColor Cyan }
function Write-Warn2($msg) { Write-Host $msg -ForegroundColor Yellow }

function Download-File($url, $outFile) {
    # Returns $true on success, $false on failure (no throw, so callers can try mirrors).
    try {
        Write-Host "  downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $outFile -UseBasicParsing
        return (Test-Path $outFile)
    } catch {
        Write-Warn2 "  download failed: $($_.Exception.Message)"
        return $false
    }
}

# ---------------------------------------------------------------------------
# 1. .NET 8 SDK
# ---------------------------------------------------------------------------
function Ensure-DotNet {
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        if ((dotnet --list-sdks) -match '^8\.') {
            Write-Host "Found .NET SDK: $((dotnet --version))"
            return
        }
    }

    Write-Step "Installing .NET 8 SDK"
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        try {
            winget install --id Microsoft.DotNet.SDK.8 --silent --accept-source-agreements --accept-package-agreements | Out-Null
        } catch { Write-Warn2 "winget .NET install failed; trying dotnet-install script." }
    }

    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        $installDir = Join-Path $env:USERPROFILE ".dotnet"
        $dl = Join-Path $env:TEMP "dotnet-install.ps1"
        if (-not (Download-File "https://dot.net/v1/dotnet-install.ps1" $dl)) {
            throw "Could not download the .NET install script. Check your internet/proxy, or install the .NET 8 SDK from https://dotnet.microsoft.com/download and re-run."
        }
        & $dl -Channel "8.0" -InstallDir $installDir
        $env:PATH = "$installDir;$env:PATH"
    }

    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "The .NET 8 SDK is still not available after install. Install it from https://dotnet.microsoft.com/download and re-run."
    }
    Write-Host "Using .NET SDK: $((dotnet --version))"
}

# ---------------------------------------------------------------------------
# 2. Inno Setup compiler (ISCC.exe) - PORTABLE local install, no admin needed
# ---------------------------------------------------------------------------
function Resolve-Iscc {
    $cands = @(
        (Join-Path $root "tools\innosetup\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )
    foreach ($c in $cands) { if ($c -and (Test-Path $c)) { return $c } }
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Ensure-InnoSetup {
    $found = Resolve-Iscc
    if ($found) { $script:Iscc = $found; Write-Host "Found Inno Setup compiler: $found"; return }

    Write-Step "Setting up a portable Inno Setup 6 compiler in tools\innosetup"
    $toolsDir = Join-Path $root "tools\innosetup"
    New-Item -ItemType Directory -Force -Path $toolsDir | Out-Null
    $installer = Join-Path $env:TEMP "innosetup-setup.exe"

    # Try a pinned version first, then the always-latest redirect.
    $urls = @(
        "https://files.jrsoftware.org/is/6/innosetup-6.2.2.exe",
        "https://jrsoftware.org/download.php/is.exe"
    )
    $ok = $false
    foreach ($u in $urls) { if (Download-File $u $installer) { $ok = $true; break } }
    if (-not $ok) {
        throw "Could not download Inno Setup. If this machine has no internet access, build via GitHub Actions instead (see README), or copy a portable Inno Setup into tools\innosetup\ISCC.exe."
    }

    # /PORTABLE=1 -> no registry, no admin; /DIR -> our local tools folder.
    $argLine = "/PORTABLE=1 /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$toolsDir`""
    Write-Host "  installing portable Inno Setup..."
    Start-Process -FilePath $installer -ArgumentList $argLine -Wait

    $found = Resolve-Iscc
    if (-not $found) {
        # Last resort: search recursively in case the installer placed ISCC elsewhere.
        $hit = Get-ChildItem -Path $toolsDir -Recurse -Filter "ISCC.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $hit) {
            $hit = Get-ChildItem -Path "$env:ProgramFiles", "${env:ProgramFiles(x86)}" -Recurse -Filter "ISCC.exe" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match 'Inno Setup' } | Select-Object -First 1
        }
        if ($hit) { $found = $hit.FullName }
    }
    if (-not $found) {
        throw "Inno Setup ran but ISCC.exe was not found. Install Inno Setup 6 once from https://jrsoftware.org/isdl.php (or copy a portable copy to tools\innosetup\ISCC.exe) and re-run."
    }
    $script:Iscc = $found
    Write-Host "Inno Setup compiler ready: $found"
}

# ---------------------------------------------------------------------------
# 3. WinDivert files (driver + dll) -> native\
# ---------------------------------------------------------------------------
function Ensure-WinDivert {
    $native = Join-Path $root "native"
    New-Item -ItemType Directory -Force -Path $native | Out-Null

    if (Test-Path (Join-Path $native "WinDivert.dll")) {
        Write-Host "WinDivert files already present in native\."
        return
    }

    Write-Step "Downloading WinDivert $WinDivertVersion"
    $zipName = "WinDivert-$WinDivertVersion-A.zip"
    $url = "https://github.com/basil00/WinDivert/releases/download/v$WinDivertVersion/$zipName"
    $zip = Join-Path $env:TEMP $zipName
    $extract = Join-Path $env:TEMP "windivert_$WinDivertVersion"

    if (-not (Download-File $url $zip)) {
        throw "Could not download WinDivert. Check internet/proxy, or place WinDivert.dll + WinDivert64.sys in native\ manually and re-run."
    }
    if (Test-Path $extract) { Remove-Item $extract -Recurse -Force }
    Expand-Archive -Path $zip -DestinationPath $extract -Force

    $dll = Get-ChildItem $extract -Recurse -Filter "WinDivert.dll"   | Where-Object { $_.FullName -match '\\x64\\' } | Select-Object -First 1
    $sys = Get-ChildItem $extract -Recurse -Filter "WinDivert64.sys" | Select-Object -First 1
    $cat = Get-ChildItem $extract -Recurse -Filter "WinDivert64.cat" | Select-Object -First 1
    if (-not $dll) { $dll = Get-ChildItem $extract -Recurse -Filter "WinDivert.dll" | Select-Object -First 1 }

    if (-not $dll -or -not $sys) { throw "WinDivert archive did not contain the expected x64 files." }

    Copy-Item $dll.FullName (Join-Path $native "WinDivert.dll") -Force
    Copy-Item $sys.FullName (Join-Path $native "WinDivert64.sys") -Force
    if ($cat) { Copy-Item $cat.FullName (Join-Path $native "WinDivert64.cat") -Force }
    Write-Host "WinDivert x64 files placed in native\."
}

# ---------------------------------------------------------------------------
# 4. Self-contained publish (UI + service share one runtime folder)
# ---------------------------------------------------------------------------
function Publish-App {
    Write-Step "Publishing self-contained ($Rid)"
    $out = Join-Path $root "publish\app"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $out | Out-Null

    $common = @("-c", $Configuration, "-r", $Rid, "--self-contained", "true", "-p:PublishSingleFile=false", "-p:DebugType=none", "-o", $out)

    dotnet publish "src\ZLimiter.Service\ZLimiter.Service.csproj" @common
    if ($LASTEXITCODE -ne 0) { throw "Service publish failed." }

    dotnet publish "src\ZLimiter.UI\ZLimiter.UI.csproj" @common
    if ($LASTEXITCODE -ne 0) { throw "UI publish failed." }

    Copy-Item (Join-Path $root "native\*") $out -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $out "PUT_WINDIVERT_FILES_HERE.txt") -ErrorAction SilentlyContinue

    if (-not (Test-Path (Join-Path $out "WinDivert.dll"))) {
        Write-Warn2 "WARNING: WinDivert.dll missing from publish output - limiting will be disabled until added."
    }
    Write-Host "Published to $out"
}

# ---------------------------------------------------------------------------
# 5. Compile the installer
# ---------------------------------------------------------------------------
function Build-Installer {
    Write-Step "Compiling installer with Inno Setup"
    New-Item -ItemType Directory -Force -Path (Join-Path $root "dist") | Out-Null
    & $script:Iscc (Join-Path $root "installer\zlimiter.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed (ISCC exit $LASTEXITCODE)." }
}

# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------
try {
    Write-Host "ZLimiter release build starting in $root" -ForegroundColor Green
    Ensure-DotNet
    Ensure-InnoSetup
    Ensure-WinDivert
    Publish-App
    Build-Installer

    $exe = Join-Path $root "dist\ZLimiterSetup.exe"
    if (Test-Path $exe) {
        $sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
        Write-Host "`n============================================================" -ForegroundColor Green
        Write-Host "Release installer created: dist/ZLimiterSetup.exe" -ForegroundColor Green
        Write-Host ("Full path: " + $exe + "  (" + $sizeMb + " MB)") -ForegroundColor Green
        Write-Host "============================================================" -ForegroundColor Green
        exit 0
    } else {
        throw "Build finished but dist\ZLimiterSetup.exe was not found."
    }
}
catch {
    Write-Host ("`nBUILD FAILED: " + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
