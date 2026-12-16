param(
    [string]$Bs1408Dir = "D:\steam\steamapps\common\Beat Saber",
    [string]$Bs1470Dir = "D:\BSManager\BSInstances\1.47.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Write-Host "=================================================" -ForegroundColor Cyan
Write-Host " VortexMR — Full Build & Verification Suite" -ForegroundColor Cyan
Write-Host "=================================================" -ForegroundColor Cyan

Write-Host "`n[1/4] Building VortexMR.Bridge against Beat Saber 1.40.8 (Unity 2022)..." -ForegroundColor Yellow
if (Test-Path $Bs1408Dir) {
    dotnet build "$root\src\VortexMR.Bridge\VortexMR.Bridge.csproj" -c Release -p:BeatSaberDir="$Bs1408Dir" -v minimal
    if ($LASTEXITCODE -ne 0) { exit 1 }
} else {
    Write-Host "  SKIP: $Bs1408Dir not found" -ForegroundColor DarkYellow
}

Write-Host "`n[2/4] Building VortexMR.Bridge against Beat Saber 1.47.0 (Unity 6)..." -ForegroundColor Yellow
if (Test-Path $Bs1470Dir) {
    dotnet build "$root\src\VortexMR.Bridge\VortexMR.Bridge.csproj" -c Release -p:BeatSaberDir="$Bs1470Dir" -v minimal
    if ($LASTEXITCODE -ne 0) { exit 1 }
} else {
    Write-Host "  SKIP: $Bs1470Dir not found" -ForegroundColor DarkYellow
}

Write-Host "`n[3/4] Building VortexMR.App (WPF + D3D11 + ONNX DirectML + Spout2)..." -ForegroundColor Yellow
dotnet build "$root\src\VortexMR.App\VortexMR.App.csproj" -c Release -v minimal
if ($LASTEXITCODE -ne 0) { exit 1 }

$bridgeCopy = "$root\src\VortexMR.App\bin\Release\net9.0-windows\VortexMR.Bridge.dll"
if (-not (Test-Path $bridgeCopy)) {
    Write-Host "FAIL: VortexMR.Bridge.dll missing next to VortexMR.exe!" -ForegroundColor Red
    exit 1
}
Write-Host "  OK: VortexMR.Bridge.dll bundled next to VortexMR.exe" -ForegroundColor Green

Write-Host "`n[4/4] Running Hardware GPU, PnP Calibration, IPC & Spout2 Tests..." -ForegroundColor Yellow
dotnet run --project "$root\tests\VortexMR.Tests\VortexMR.Tests.csproj" -c Release
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host "`nALL VORTEXMR CHECKS PASSED!" -ForegroundColor Green
exit 0
