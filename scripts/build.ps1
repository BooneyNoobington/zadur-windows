[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [switch]$SkipEditor,
    [switch]$SkipRestore,
    [switch]$RunTests,
    [switch]$RunSelfTest
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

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

    if (-not $SkipRestore) {
        Write-Host "==> Restoring NuGet packages..." -ForegroundColor Cyan
        & dotnet restore Zadur.sln -p:Platform=x64
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed" }
    }

    Write-Host "==> Building Zadur.Core, Zadur.Askpass, Zadur.Core.Tests..." -ForegroundColor Cyan
    & dotnet build tests\Zadur.Core.Tests\Zadur.Core.Tests.csproj -c $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Core/Tests build failed" }

    Write-Host "==> Building Zadur.App (WinUI 3 x64)..." -ForegroundColor Cyan
    & dotnet build src\Zadur.App\Zadur.App.csproj -c $Configuration -p:Platform=x64 --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Zadur.App build failed" }

    $appExe = Join-Path $root "src\Zadur.App\bin\x64\$Configuration\net10.0-windows10.0.19041.0\win-x64\Zadur.exe"
    Write-Host "==> Built: $appExe" -ForegroundColor Green

    if ($RunTests) {
        Write-Host "==> Running Zadur.Core.Tests..." -ForegroundColor Cyan
        $testExe = Join-Path $root "tests\Zadur.Core.Tests\bin\$Configuration\net10.0\Zadur.Core.Tests.exe"
        & $testExe
        if ($LASTEXITCODE -ne 0) { throw "Zadur.Core.Tests failed" }
    }

    if ($RunSelfTest) {
        Write-Host "==> Running Zadur.exe --selftest..." -ForegroundColor Cyan
        & $appExe --selftest
        if ($LASTEXITCODE -ne 0) { throw "Zadur.exe --selftest failed" }
    }
} finally {
    Pop-Location
}
