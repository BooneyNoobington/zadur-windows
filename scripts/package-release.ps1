[CmdletBinding()]
param(
    [string]$Version = "1.2.0-beta.1",
    [switch]$SkipEditor,
    [switch]$SkipRestore,
    [switch]$SkipVerify
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root "publish\Zadur-$Version-win-x64"
$askpassPublishDir = Join-Path $root "publish\askpass-win-x64"
$releasesDir = Join-Path $root "releases"
$zipPath = Join-Path $releasesDir "Zadur-$Version-win-x64.zip"
$shaPath = "$zipPath.sha256"

Push-Location $root
try {
    if (-not $SkipEditor) {
        Write-Host "==> Building Zadur.Editor (CodeMirror 6 bundle)..." -ForegroundColor Cyan
        Push-Location (Join-Path $root "src\Zadur.Editor")
        try {
            if (-not (Test-Path "node_modules")) {
                & npm.cmd ci
                if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
            }
            & npm.cmd run build
            if ($LASTEXITCODE -ne 0) { throw "Editor build failed" }
        } finally {
            Pop-Location
        }
    }

    if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
    if (Test-Path $askpassPublishDir) { Remove-Item -Recurse -Force $askpassPublishDir }
    New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
    New-Item -ItemType Directory -Path $releasesDir -Force | Out-Null

    Write-Host "==> Publishing Zadur.Askpass (Release, win-x64, self-contained single-file)..." -ForegroundColor Cyan
    $askArgs = [System.Collections.Generic.List[string]]@(
        "publish", "src\Zadur.Askpass\Zadur.Askpass.csproj",
        "-c", "Release", "-r", "win-x64", "--self-contained", "true",
        "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:DebugType=None", "-p:DebugSymbols=false",
        "-p:UseSharedCompilation=false", "-m:1",
        "-o", $askpassPublishDir
    )
    if ($SkipRestore) { $askArgs.Add("--no-restore") }
    & dotnet $askArgs
    if ($LASTEXITCODE -ne 0) { throw "Zadur.Askpass publish failed" }

    Write-Host "==> Publishing Zadur.App (Release, win-x64, self-contained WinUI 3)..." -ForegroundColor Cyan
    $appArgs = [System.Collections.Generic.List[string]]@(
        "publish", "src\Zadur.App\Zadur.App.csproj",
        "-c", "Release", "-p:Platform=x64", "-r", "win-x64", "--self-contained", "true",
        "-p:DebugType=None", "-p:DebugSymbols=false",
        "-p:UseSharedCompilation=false", "-m:1",
        "-o", $publishDir
    )
    if ($SkipRestore) { $appArgs.Add("--no-restore") }
    & dotnet $appArgs
    if ($LASTEXITCODE -ne 0) { throw "Zadur.App publish failed" }

    # Replace the framework-dependent Zadur.Askpass copy with the self-contained single-file binary
    Get-ChildItem -Path $publishDir -Filter "Zadur.Askpass.*" | Remove-Item -Force -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $askpassPublishDir "Zadur.Askpass.exe") (Join-Path $publishDir "Zadur.Askpass.exe") -Force

    # Strip leftover PDBs from NuGet packages to keep the release ZIP clean
    Get-ChildItem -Path $publishDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

    # Include friendly tester guide & release notes inside the ZIP
    Copy-Item (Join-Path $root "RELEASE-NOTES.md") (Join-Path $publishDir "RELEASE-NOTES.md") -Force

    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Write-Host "==> Creating release archive: $zipPath" -ForegroundColor Cyan
    [System.IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)

    $hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $zipPath)" | Set-Content -Path $shaPath -Encoding ASCII
    $sizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    Write-Host "==> Created: $zipPath ($sizeMb MB)" -ForegroundColor Green
    Write-Host "==> SHA-256: $hash" -ForegroundColor Green

    if (-not $SkipVerify) {
        Write-Host "==> Verifying extracted tester ZIP (--selftest)..." -ForegroundColor Cyan
        $verifyDir = Join-Path $env:TEMP "zadur-rel-verify-$(Get-Random)"
        try {
            [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $verifyDir)
            $exe = Join-Path $verifyDir "Zadur-$Version-win-x64\Zadur.exe"
            if (-not (Test-Path $exe)) { throw "Zadur.exe missing inside release ZIP" }
            $outF = Join-Path $verifyDir "selftest.json"
            $errF = Join-Path $verifyDir "selftest.err"
            $p = Start-Process -FilePath $exe -ArgumentList "--selftest" -Wait -PassThru -NoNewWindow -RedirectStandardOutput $outF -RedirectStandardError $errF
            if ($p.ExitCode -ne 0) {
                $err = Get-Content $errF -Raw -ErrorAction SilentlyContinue
                throw "Extracted Zadur.exe --selftest failed (exit $($p.ExitCode)): $err"
            }
            Write-Host (Get-Content $outF -Raw)
        } finally {
            Remove-Item -Recurse -Force $verifyDir -ErrorAction SilentlyContinue
        }
    }
} finally {
    Pop-Location
}
