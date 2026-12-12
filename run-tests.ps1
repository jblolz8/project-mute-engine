param(
    [switch]$SkipGpuStress
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $repoRoot

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  Project Mute Engine - Automated Verification Suite" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

Write-Host "`n[1/4] Building Solution (Debug)..." -ForegroundColor Yellow
dotnet build ProjectMuteEngine.sln -v minimal
if ($LASTEXITCODE -ne 0) { throw "Solution build failed with exit code $LASTEXITCODE" }

Write-Host "`n[2/4] Running xUnit Automated Tests (DSL, Fuzz, Archive & Headless ImGui UI)..." -ForegroundColor Yellow
dotnet test tests/MuteEngine.Tests/MuteEngine.Tests.csproj --no-build --logger "console;verbosity=normal"
if ($LASTEXITCODE -ne 0) { throw "xUnit test suite failed with exit code $LASTEXITCODE" }

if (-not $SkipGpuStress) {
    Write-Host "`n[3/4] Running Windowed GPU + Audio Interactive Stress Bot (Vulkan 1.3)..." -ForegroundColor Yellow
    dotnet run --project src/MuteEngine.Studio/MuteEngine.Studio.csproj --no-build -- --stress-test
    if ($LASTEXITCODE -ne 0) { throw "Vulkan GPU stress bot failed with exit code $LASTEXITCODE" }

    Write-Host "`n[4/4] Running Windowed GPU + Audio Interactive Stress Bot (OpenGL 4.1 Core)..." -ForegroundColor Yellow
    dotnet run --project src/MuteEngine.Studio/MuteEngine.Studio.csproj --no-build -- --opengl --stress-test
    if ($LASTEXITCODE -ne 0) { throw "OpenGL GPU stress bot failed with exit code $LASTEXITCODE" }
}

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host "  ALL AUTOMATED TESTS & STRESS SUITES PASSED!" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
