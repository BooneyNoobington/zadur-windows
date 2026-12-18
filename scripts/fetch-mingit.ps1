[CmdletBinding()]
param(
    [string]$TargetDir
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$MinGitVersion = "2.56.1.2"
$MinGitTag = "v2.56.1.windows.2"
$MinGitFile = "MinGit-$MinGitVersion-64-bit.zip"
$MinGitUrl = "https://github.com/git-for-windows/git/releases/download/$MinGitTag/$MinGitFile"
$MinGitSha256 = "e9a9cad9be796c049d2bf709aadb728d85615011675b8e0c67548bda66f30d28"

$root = Split-Path -Parent $PSScriptRoot
$cacheDir = Join-Path $root "vendor\cache"
$defaultExtract = Join-Path $root "vendor\mingit-$MinGitVersion"
if (-not $TargetDir) { $TargetDir = $defaultExtract }

New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
$zipPath = Join-Path $cacheDir $MinGitFile

if (-not (Test-Path $zipPath)) {
    Write-Host "==> Downloading $MinGitFile (~50 MB)..." -ForegroundColor Cyan
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $MinGitUrl -OutFile $zipPath -UseBasicParsing
}

Write-Host "==> Verifying SHA-256 of $MinGitFile..." -ForegroundColor Cyan
$actual = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $MinGitSha256) {
    Remove-Item -Force $zipPath -ErrorAction SilentlyContinue
    throw "SHA-256 mismatch for $MinGitFile! Expected $MinGitSha256, got $actual."
}

$gitExe = Join-Path $TargetDir "cmd\git.exe"
if (-not (Test-Path $gitExe)) {
    if (Test-Path $TargetDir) { Remove-Item -Recurse -Force $TargetDir }
    New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
    Write-Host "==> Extracting MinGit to $TargetDir..." -ForegroundColor Cyan
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $TargetDir)
}

if (-not (Test-Path $gitExe)) {
    throw "Extraction succeeded but cmd\git.exe was not found in $TargetDir"
}

Write-Host "==> MinGit ready: $gitExe" -ForegroundColor Green
Write-Output $TargetDir
