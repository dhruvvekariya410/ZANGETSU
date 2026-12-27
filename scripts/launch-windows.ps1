# Launches ZANGETSU on Windows using the native WebView2 app (dist\app\ZangetsuApp.exe)
# or falls back to frameless Microsoft Edge / Chrome / Brave --app mode.
param(
  [int]$Port = 3737
)
$ErrorActionPreference = "SilentlyContinue"
$Root = Split-Path -Parent $PSScriptRoot
$AppDir = Join-Path $Root "dist\app"
$AppExe = Join-Path $AppDir "ZangetsuApp.exe"
$CliExe = Join-Path $AppDir "zangetsu-cli.exe"
$Url = "http://127.0.0.1:$Port/"

if (Test-Path $AppExe) {
  Start-Process -FilePath $AppExe -ArgumentList "port=$Port" -WorkingDirectory $AppDir | Out-Null
  exit 0
}

function Test-PortOpen([int]$p) {
  try {
    $tcp = New-Object System.Net.Sockets.TcpClient
    $ar = $tcp.BeginConnect("127.0.0.1", $p, $null, $null)
    $ok = $ar.AsyncWaitHandle.WaitOne(250, $false)
    if ($ok -and $tcp.Connected) { $tcp.Close(); return $true }
    $tcp.Close()
  } catch {}
  return $false
}

if (-not (Test-PortOpen $Port) -and (Test-Path $CliExe)) {
  Start-Process -FilePath $CliExe -ArgumentList "ui", "port=$Port" -WorkingDirectory $AppDir -WindowStyle Hidden | Out-Null
  for ($i = 0; $i -lt 50; $i++) {
    if (Test-PortOpen $Port) { break }
    Start-Sleep -Milliseconds 200
  }
}

$browsers = @(
  "$env:ProgramFiles(x86)\Microsoft\Edge\Application\msedge.exe",
  "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
  "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
  "$env:LocalAppData\BraveSoftware\Brave-Browser\Application\brave.exe"
)
foreach ($b in $browsers) {
  if ($b -and (Test-Path $b)) {
    Start-Process -FilePath $b -ArgumentList "--app=$Url", "--window-size=1280,820" | Out-Null
    exit 0
  }
}
Start-Process $Url | Out-Null
