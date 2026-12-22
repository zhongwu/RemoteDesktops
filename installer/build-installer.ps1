<#
.SYNOPSIS
  Builds the RemoteDesktops MSI installer.

.DESCRIPTION
  1. Publishes RemoteDesktops into artifacts\publish.
  2. Builds the WiX project, producing artifacts\installer\RemoteDesktops-<version>-x64.msi.

  Requires the .NET SDK only. WiX is restored from NuGet automatically.

.PARAMETER Version
  MSI product version (x.y.z). Default 1.0.0.

.PARAMETER FrameworkDependent
  Produce a small installer that needs the .NET 10 Desktop Runtime on the target machine.
  By default the app is self-contained (larger, but runs on a clean machine); that needs the .NET runtime
  packages from NuGet, so it requires internet access the first time.

.EXAMPLE
  .\installer\build-installer.ps1 -Version 1.2.0 -FrameworkDependent
#>
param(
    [string]$Version = "1.0.0",
    [string]$Runtime = "win-x64",
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"

$root    = Split-Path $PSScriptRoot -Parent
$staging = Join-Path $root "artifacts\publish"
$wixproj = Join-Path $PSScriptRoot "RemoteDesktops.Setup\RemoteDesktops.Setup.wixproj"
$selfContained = if ($FrameworkDependent) { "false" } else { "true" }

if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }

Write-Host "Publishing RemoteDesktops (self-contained: $selfContained) ..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "RemoteDesktops.csproj") `
    -c Release -r $Runtime --self-contained $selfContained `
    -p:Version=$Version -p:DebugType=None -p:DebugSymbols=false `
    -o $staging
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "Building MSI ..." -ForegroundColor Cyan
dotnet build $wixproj -c Release -p:ProductVersion=$Version -p:StagingDir=$staging
if ($LASTEXITCODE -ne 0) { throw "WiX build failed" }

$msi = Get-ChildItem (Join-Path $root "artifacts\installer") -Filter "*.msi" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Write-Host ""
Write-Host "Installer: $($msi.FullName)" -ForegroundColor Green
