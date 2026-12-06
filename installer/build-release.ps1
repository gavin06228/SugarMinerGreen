param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host "=== 1. Running Release Build & All Unit Tests ===" -ForegroundColor Green
dotnet test SugarMinerGreen.slnx -c Release
if ($LASTEXITCODE -ne 0) { throw "Tests failed. Packaging aborted." }

$publishAppDir = Join-Path $root "publish\win-x64-app"
$portableStageDir = Join-Path $root "publish\portable-stage"
$installerPayloadDir = Join-Path $root "installer\SugarMinerGreen.Installer\Payload"
$installerPublishDir = Join-Path $root "publish\win-x64-installer"
$distDir = Join-Path $root "dist"

foreach ($d in @($publishAppDir, $portableStageDir, $installerPayloadDir, $installerPublishDir, $distDir)) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
    New-Item -ItemType Directory -Path $d -Force | Out-Null
}

Write-Host "=== 2. Publishing Self-Contained SugarMinerGreen.exe (win-x64) ===" -ForegroundColor Green
dotnet publish src/SugarMinerGreen.App/SugarMinerGreen.App.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $publishAppDir

Write-Host "=== 3. Creating Portable ZIP Package ===" -ForegroundColor Green
Copy-Item "$publishAppDir\*" $portableStageDir -Recurse -Force
$portableDataDir = Join-Path $portableStageDir "PortableData"
New-Item -ItemType Directory -Path $portableDataDir -Force | Out-Null
Set-Content -Path (Join-Path $portableDataDir "PORTABLE_MODE.txt") -Value "Keep this PortableData folder next to SugarMinerGreen.exe to store all launcher data, instances, and backups portably." -Encoding UTF8

$portableZip = Join-Path $distDir "SugarMinerGreen-Portable-$Version-win-x64.zip"
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
Compress-Archive -Path "$portableStageDir\*" -DestinationPath $portableZip -CompressionLevel Optimal

Write-Host "=== 4. Embedding App Payload & Building Windows Setup EXE ===" -ForegroundColor Green
$payloadZip = Join-Path $installerPayloadDir "app.zip"
Compress-Archive -Path "$publishAppDir\*" -DestinationPath $payloadZip -CompressionLevel Optimal

dotnet publish installer/SugarMinerGreen.Installer/SugarMinerGreen.Installer.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $installerPublishDir

$setupExe = Join-Path $distDir "SugarMinerGreen-Setup-$Version-win-x64.exe"
Copy-Item (Join-Path $installerPublishDir "SugarMinerGreen-Setup.exe") $setupExe -Force

Write-Host "=== Release Packaging Complete ===" -ForegroundColor Cyan
Get-ChildItem $distDir | Select-Object Name, @{Name='SizeMB';Expression={[math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
