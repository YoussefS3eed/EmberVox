param(
    [string]$Version = "1.0.0",
    [string]$OutputDir = "dist\installers"
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$PublishDir = Join-Path $RepoRoot "dist\publish-win-x64"
$OutPath = Join-Path $RepoRoot $OutputDir
$MsiPath = Join-Path $OutPath "EmberVox-$Version-win-x64.msi"
$IconPath = Join-Path $RepoRoot "src\EmberVox.Desktop\Assets\embervox.ico"
$WxsPath = Join-Path $PSScriptRoot "EmberVox.wxs"

New-Item -ItemType Directory -Force -Path $OutPath | Out-Null
Remove-Item -Recurse -Force $PublishDir -ErrorAction SilentlyContinue

Write-Host "Publishing self-contained win-x64 build..."
dotnet publish (Join-Path $RepoRoot "src\EmberVox.Desktop\EmberVox.Desktop.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -p:IncludeNativeLibrariesForSelfExtract=false `
    -o $PublishDir --nologo

# Strip non-win-x64 native runtimes to keep MSI compact
$rtDir = Join-Path $PublishDir "runtimes"
if (Test-Path $rtDir) {
    Get-ChildItem $rtDir -Directory | Where-Object { $_.Name -ne "win-x64" } | Remove-Item -Recurse -Force
}

# Remove PDB debug symbols from MSI
Get-ChildItem -Path $PublishDir -Recurse -Filter "*.pdb" | Remove-Item -Force

# Ensure WiX v5 CLI is installed
if (-not (Get-Command wix -ErrorAction SilentlyContinue)) {
    Write-Host "Installing WiX Toolset v5 dotnet global tool..."
    dotnet tool install --global wix --version 5.0.2
    $env:Path = "$env:USERPROFILE\.dotnet\tools;$env:Path"
}

Write-Host "Building MSI: $MsiPath"
wix build $WxsPath `
    -arch x64 `
    -d PublishDir="$PublishDir" `
    -d IconPath="$IconPath" `
    -o $MsiPath

$sizeMb = [math]::Round((Get-Item $MsiPath).Length / 1MB, 2)
Write-Host "Built $MsiPath ($sizeMb MB)"
