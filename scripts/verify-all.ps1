param(
    [string]$Bs1408Dir = "D:\steam\steamapps\common\Beat Saber",
    [string]$Bs1470Dir = "D:\BSManager\BSInstances\1.47.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Write-Host "=================================================" -ForegroundColor Cyan
Write-Host " VortexMR — Full Build & Verification Suite" -ForegroundColor Cyan
Write-Host "=================================================" -ForegroundColor Cyan

Write-Host "`n[1/5] Building BSIPA Bridge against Beat Saber 1.40.8 (Unity 2022)..." -ForegroundColor Yellow
if (Test-Path $Bs1408Dir) {
    dotnet build "$root\src\VortexMR.Bridge\VortexMR.Bridge.csproj" -c Release -p:BeatSaberDir="$Bs1408Dir" -v minimal
    if ($LASTEXITCODE -ne 0) { exit 1 }
}

Write-Host "`n[2/5] Building BSIPA Bridge against Beat Saber 1.47.0 (Unity 6)..." -ForegroundColor Yellow
if (Test-Path $Bs1470Dir) {
    dotnet build "$root\src\VortexMR.Bridge\VortexMR.Bridge.csproj" -c Release -p:BeatSaberDir="$Bs1470Dir" -v minimal
    if ($LASTEXITCODE -ne 0) { exit 1 }
}

Write-Host "`n[3/5] Building Universal BepInEx & MelonLoader Unity VR Bridges..." -ForegroundColor Yellow
dotnet build "$root\src\VortexMR.Bridge.BepInEx\VortexMR.Bridge.BepInEx.csproj" -c Release -p:BeatSaberDir="$Bs1408Dir" -v minimal
if ($LASTEXITCODE -ne 0) { exit 1 }
dotnet build "$root\src\VortexMR.Bridge.MelonLoader\VortexMR.Bridge.MelonLoader.csproj" -c Release -p:BeatSaberDir="$Bs1408Dir" -v minimal
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host "`n[4/5] Building VortexMR.App (WPF + D3D11 + ONNX DirectML + Spout2)..." -ForegroundColor Yellow
dotnet build "$root\src\VortexMR.App\VortexMR.App.csproj" -c Release -v minimal
if ($LASTEXITCODE -ne 0) { exit 1 }

$outDir = "$root\src\VortexMR.App\bin\Release\net9.0-windows"
foreach ($dll in @("VortexMR.Bridge.dll", "VortexMR.Bridge.BepInEx.dll", "VortexMR.Bridge.MelonLoader.dll")) {
    if (-not (Test-Path (Join-Path $outDir $dll))) {
        Write-Host "FAIL: $dll missing next to VortexMR.exe!" -ForegroundColor Red
        exit 1
    }
    Write-Host "  OK: $dll bundled next to VortexMR.exe" -ForegroundColor Green
}

Write-Host "`n[5/5] Running Hardware GPU, PnP Calibration, Multi-Game, IPC & Spout2 Tests..." -ForegroundColor Yellow
dotnet run --project "$root\tests\VortexMR.Tests\VortexMR.Tests.csproj" -c Release
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host "`nALL VORTEXMR CHECKS PASSED!" -ForegroundColor Green
exit 0
