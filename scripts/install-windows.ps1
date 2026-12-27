# ZANGETSU Windows Terminal Installer (PowerShell 5.1 / 7+)
# Installs every required component from the terminal without manual browser downloads:
#   - Git                    : https://git-scm.com/download/win (winget: Git.Git)
#   - .NET 10 SDK            : https://dotnet.microsoft.com/en-us/download/dotnet/10.0 (winget: Microsoft.DotNet.SDK.10)
#   - Edge WebView2 Runtime  : https://go.microsoft.com/fwlink/p/?LinkId=2124703 (winget: Microsoft.EdgeWebView2Runtime)
#   - FFmpeg (optional)      : https://www.gyan.dev/ffmpeg/builds/ (winget: Gyan.FFmpeg.Essentials)
#   - ZANGETSU repository    : https://github.com/dhruvvekariya410/ZANGETSU.git (branch: zorin-fix)
#   - Silero VAD model       : https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx
#   - GTCRN denoiser model   : https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx
#   - Sherpa-ONNX wake word  : https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\scripts\install-windows.ps1 [-NoLaunch] [-SkipModels] [-SkipFfmpeg]

param(
  [string]$InstallDir = "$HOME\ZANGETSU",
  [string]$Branch = "zorin-fix",
  [string]$RepoUrl = "https://github.com/dhruvvekariya410/ZANGETSU.git",
  [switch]$NoLaunch,
  [switch]$SkipModels,
  [switch]$SkipFfmpeg
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Step($msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Ok($msg)   { Write-Host "[PASS] $msg" -ForegroundColor Green }
function Warn($msg) { Write-Host "[WARN] $msg" -ForegroundColor Yellow }
function Fail($msg) { Write-Host "[FAIL] $msg" -ForegroundColor Red }

function Refresh-Path {
  $machine = [Environment]::GetEnvironmentVariable("Path", "Machine")
  $user    = [Environment]::GetEnvironmentVariable("Path", "User")
  $dotnetUser = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
  $parts = @($machine, $user)
  if (Test-Path $dotnetUser) { $parts += $dotnetUser }
  $env:Path = ($parts -join ";")
}

function Has-Winget {
  return [bool](Get-Command winget -ErrorAction SilentlyContinue)
}

function Install-WingetPackage([string]$Id, [string]$Label, [string]$Url) {
  if (-not (Has-Winget)) {
    Warn "winget not found for $Label ($Url)."
    return $false
  }
  Write-Host "Installing $Label via winget ($Id)..." -ForegroundColor Gray
  winget install --id $Id -e --accept-package-agreements --accept-source-agreements --silent
  Refresh-Path
  return ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq -1978335189) # 0 or already installed
}

function Test-DotNet10 {
  if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
  try {
    $sdks = dotnet --list-sdks 2>$null
    return [bool]($sdks | Where-Object { $_ -match "^10\." })
  } catch { return $false }
}

function Test-WebView2 {
  $keys = @(
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
    "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
    "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
  )
  foreach ($k in $keys) {
    if (Test-Path $k) {
      $pv = (Get-ItemProperty $k -ErrorAction SilentlyContinue).pv
      if ($pv -and $pv -ne "0.0.0.0") { return $true }
    }
  }
  return $false
}

function Download-File([string]$Url, [string]$OutFile) {
  if ((Test-Path $OutFile) -and (Get-Item $OutFile).Length -gt 0) {
    Write-Host "have  $OutFile" -ForegroundColor Gray
    return
  }
  Write-Host "get   $OutFile" -ForegroundColor Gray
  $part = "$OutFile.part"
  Invoke-WebRequest -Uri $Url -OutFile $part -UseBasicParsing
  Move-Item -Force $part $OutFile
}

Write-Host "=== ZANGETSU Windows Installer ===" -ForegroundColor Cyan
Write-Host "Install folder: $InstallDir (branch: $Branch)"

# 1. Git
Step "Checking Git"
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
  if (-not (Install-WingetPackage "Git.Git" "Git" "https://git-scm.com/download/win")) {
    Fail "Git is required. Install from https://git-scm.com/download/win and re-run."
    exit 1
  }
}
if (Get-Command git -ErrorAction SilentlyContinue) { Ok "Git ready: $(git --version)" }
else { Fail "Git still not on PATH. Open a new PowerShell window and re-run."; exit 1 }

# 2. .NET 10 SDK
Step "Checking .NET 10 SDK"
if (-not (Test-DotNet10)) {
  $installed = Install-WingetPackage "Microsoft.DotNet.SDK.10" ".NET 10 SDK" "https://dotnet.microsoft.com/en-us/download/dotnet/10.0"
  if (-not $installed -or -not (Test-DotNet10)) {
    Write-Host "Falling back to official dotnet-install.ps1 (https://dot.net/v1/dotnet-install.ps1)..." -ForegroundColor Gray
    $dotnetDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
    $installer = Join-Path $env:TEMP "dotnet-install.ps1"
    Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installer -UseBasicParsing
    & $installer -Channel 10.0 -InstallDir $dotnetDir
    $env:DOTNET_ROOT = $dotnetDir
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if ($userPath -notlike "*$dotnetDir*") {
      [Environment]::SetEnvironmentVariable("Path", "$dotnetDir;$userPath", "User")
    }
    Refresh-Path
  }
}
if (Test-DotNet10) { Ok ".NET 10 SDK ready: $(dotnet --version)" }
else { Fail ".NET 10 SDK was not found. Install from https://dotnet.microsoft.com/en-us/download/dotnet/10.0"; exit 1 }

# 3. Microsoft Edge WebView2 Runtime
Step "Checking Microsoft Edge WebView2 Runtime"
if (-not (Test-WebView2)) {
  $wvOk = Install-WingetPackage "Microsoft.EdgeWebView2Runtime" "Edge WebView2 Runtime" "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
  if (-not $wvOk -and -not (Test-WebView2)) {
    Write-Host "Downloading Evergreen WebView2 bootstrapper (https://go.microsoft.com/fwlink/p/?LinkId=2124703)..." -ForegroundColor Gray
    try {
      $wvExe = Join-Path $env:TEMP "MicrosoftEdgeWebview2Setup.exe"
      Invoke-WebRequest -Uri "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -OutFile $wvExe -UseBasicParsing
      Start-Process -FilePath $wvExe -ArgumentList "/silent", "/install" -Wait
      Remove-Item $wvExe -Force -ErrorAction SilentlyContinue
    } catch {
      Warn "WebView2 install failed; ZANGETSU will fall back to Edge/Chrome --app mode."
    }
  }
}
if (Test-WebView2) { Ok "WebView2 Runtime ready" } else { Warn "WebView2 Runtime missing — Edge/Chrome --app fallback will be used." }

# 4. Optional FFmpeg (media silence-cutting / subtitles)
if (-not $SkipFfmpeg) {
  Step "Checking FFmpeg (optional media tools)"
  if (-not (Get-Command ffmpeg -ErrorAction SilentlyContinue)) {
    if (Install-WingetPackage "Gyan.FFmpeg.Essentials" "FFmpeg Essentials" "https://www.gyan.dev/ffmpeg/builds/") {
      Ok "FFmpeg installed"
    } else {
      Warn "FFmpeg skipped (optional). Install later via: winget install Gyan.FFmpeg.Essentials"
    }
  } else {
    Ok "FFmpeg ready"
  }
}

# 5. Clone or update ZANGETSU repository
Step "Fetching ZANGETSU ($RepoUrl, branch $Branch)"
if (Test-Path (Join-Path $InstallDir ".git")) {
  git -C $InstallDir fetch origin $Branch
  git -C $InstallDir checkout $Branch
  git -C $InstallDir pull --ff-only origin $Branch
  Ok "Updated existing repo at $InstallDir"
} else {
  if (Test-Path $InstallDir) {
    $backup = "$InstallDir-backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    Rename-Item $InstallDir $backup
    Warn "Moved previous folder to $backup"
  }
  git clone -b $Branch $RepoUrl $InstallDir
  Ok "Cloned ZANGETSU into $InstallDir"
}

# 6. Download small local VAD / denoise / wake-word ("Zangetsu") models
if (-not $SkipModels) {
  Step "Downloading local voice models (~20 MB: Silero VAD, GTCRN, Sherpa-ONNX KWS)"
  $audioDir = Join-Path $InstallDir "models\audio"
  $tmpDir   = Join-Path $InstallDir "models\tmp"
  New-Item -ItemType Directory -Force -Path $audioDir, $tmpDir | Out-Null
  $base = "https://github.com/k2-fsa/sherpa-onnx/releases/download"
  try {
    Download-File "$base/asr-models/silero_vad.onnx" (Join-Path $audioDir "silero_vad.onnx")
    Download-File "$base/speech-enhancement-models/gtcrn_simple.onnx" (Join-Path $audioDir "gtcrn_simple.onnx")
    $kwsTar = Join-Path $tmpDir "kws.tar.bz2"
    Download-File "$base/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2" $kwsTar
    $kwsOut = Join-Path $audioDir "sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01"
    if (-not (Test-Path $kwsOut)) {
      if (Get-Command tar.exe -ErrorAction SilentlyContinue) {
        tar.exe -xjf $kwsTar -C $audioDir
      } else {
        Warn "tar.exe not found; extract $kwsTar manually into $audioDir."
      }
    }
    Ok "Small voice models ready"
  } catch {
    Warn "Some voice models failed to download: $($_.Exception.Message). Online Gemini Live voice still works once you add a key."
  }
}

# 7. Build ZANGETSU binaries into dist\app
Step "Building ZANGETSU (Zangetsu.Service, Zangetsu.Cli, Zangetsu.App)"
$distApp = Join-Path $InstallDir "dist\app"
New-Item -ItemType Directory -Force -Path $distApp | Out-Null

Push-Location $InstallDir
try {
  foreach ($proj in @("Zangetsu.Service", "Zangetsu.Cli")) {
    Write-Host "Building src\$proj..." -ForegroundColor Gray
    dotnet build "src\$proj" -c Release --nologo -o $distApp
    if ($LASTEXITCODE -ne 0) { Fail "Build failed for $proj"; exit 1 }
  }
  Write-Host "Building src\Zangetsu.App (native WebView2 desktop cockpit)..." -ForegroundColor Gray
  dotnet build "src\Zangetsu.App" -c Release --nologo -o $distApp
  if ($LASTEXITCODE -eq 0) {
    Ok "Built native ZangetsuApp.exe"
  } else {
    Warn "Zangetsu.App build failed — Edge/Chrome --app launcher fallback will be used."
  }
} finally {
  Pop-Location
}

# 8. Install `zangetsu` terminal launcher and Desktop + Start Menu shortcuts
Step "Creating zangetsu command and shortcuts"
$binDir = Join-Path $env:LOCALAPPDATA "Zangetsu\bin"
New-Item -ItemType Directory -Force -Path $binDir | Out-Null
$launchPs1 = Join-Path $InstallDir "scripts\launch-windows.ps1"
$cmdPath = Join-Path $binDir "zangetsu.cmd"
@"
@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "$launchPs1" %*
"@ | Set-Content -Path $cmdPath -Encoding ASCII

$userPath = [Environment]::GetEnvironmentVariable("Path", "User")
if ($userPath -notlike "*$binDir*") {
  [Environment]::SetEnvironmentVariable("Path", "$binDir;$userPath", "User")
  $env:Path = "$binDir;$env:Path"
}

$wsh = New-Object -ComObject WScript.Shell
$iconPath = Join-Path $InstallDir "assets\zangetsu.ico"
$appExe = Join-Path $distApp "ZangetsuApp.exe"

foreach ($lnkPath in @(
  (Join-Path ([Environment]::GetFolderPath("Desktop")) "ZANGETSU.lnk"),
  (Join-Path ([Environment]::GetFolderPath("Programs")) "ZANGETSU.lnk")
)) {
  try {
    $sc = $wsh.CreateShortcut($lnkPath)
    if (Test-Path $appExe) {
      $sc.TargetPath = $appExe
      $sc.WorkingDirectory = $distApp
    } else {
      $sc.TargetPath = "powershell.exe"
      $sc.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$launchPs1`""
      $sc.WorkingDirectory = $InstallDir
    }
    if (Test-Path $iconPath) { $sc.IconLocation = $iconPath }
    $sc.Description = "ZANGETSU Desktop AI Assistant"
    $sc.Save()
    Ok "Shortcut created: $lnkPath"
  } catch {
    Warn "Could not create shortcut ${lnkPath}: $($_.Exception.Message)"
  }
}

Write-Host "`n=== ZANGETSU Windows Installation Complete ===" -ForegroundColor Green
Write-Host "Launch anytime from Desktop, Start Menu, or terminal: zangetsu"
Write-Host "Add your Gemini key inside ZANGETSU: Tools -> AI & Keys"

if (-not $NoLaunch) {
  Step "Launching ZANGETSU"
  & powershell -NoProfile -ExecutionPolicy Bypass -File $launchPs1
}
