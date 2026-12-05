<#
.SYNOPSIS
    Builds the Windows 11 MSI installer for HamLog.

.DESCRIPTION
    1. Runs unit tests (unless -SkipTests is specified).
    2. Publishes HamLog.App for win-x64 (self-contained by default so no separate .NET 10
       Desktop Runtime installation is required, or framework-dependent with -FrameworkDependent).
    3. Compiles the WiX v6 installer project into a standalone .msi file under dist\.

.EXAMPLE
    .\installer\build-installer.ps1
    .\installer\build-installer.ps1 -FrameworkDependent
    .\installer\build-installer.ps1 -Version 1.0.2 -SkipTests
#>
[CmdletBinding()]
param(
    [string]$Version = "",
    [switch]$FrameworkDependent,
    [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$appProject = Join-Path $repoRoot "src\HamLog.App\HamLog.App.csproj"
$testProject = Join-Path $repoRoot "tests\HamLog.Core.Tests\HamLog.Core.Tests.csproj"
$wixProject = Join-Path $repoRoot "installer\HamLog.Installer\HamLog.Installer.wixproj"

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csproj = Get-Content -Path $appProject
    $versionNode = $csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    $Version = if ($versionNode) { [string]$versionNode } else { "1.0.1" }
}

$selfContained = -not $FrameworkDependent.IsPresent
$flavor = if ($selfContained) { "win-x64" } else { "win-x64-fd" }
$publishDir = Join-Path $repoRoot "artifacts\publish\$flavor"
$distDir = Join-Path $repoRoot "dist"

Write-Host "Building HamLog $Version installer ($flavor, self-contained=$selfContained)..." -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "Running unit tests..." -ForegroundColor Cyan
    & dotnet test $testProject -c Release
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }
}

if (Test-Path $publishDir) {
    Remove-Item -Path $publishDir -Recurse -Force
}

Write-Host "Publishing HamLog.App to $publishDir..." -ForegroundColor Cyan
$publishArgs = @(
    "publish", $appProject,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", ($selfContained.ToString().ToLowerInvariant()),
    "-p:Version=$Version",
    "-p:DebugSymbols=false",
    "-p:DebugType=None",
    "-o", $publishDir
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

$outputName = "HamLog-$Version-$flavor"
Write-Host "Building MSI installer ($outputName.msi)..." -ForegroundColor Cyan
$wixArgs = @(
    "build", $wixProject,
    "-c", "Release",
    "-p:ProductVersion=$Version",
    "-p:PublishDir=$publishDir",
    "-p:OutputName=$outputName"
)
& dotnet @wixArgs
if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed." }

$builtMsi = Join-Path $repoRoot "installer\HamLog.Installer\bin\x64\Release\$outputName.msi"
if (-not (Test-Path $builtMsi)) {
    $builtMsi = Get-ChildItem -Path (Join-Path $repoRoot "installer\HamLog.Installer\bin") -Filter "$outputName.msi" -Recurse | Select-Object -First 1 -ExpandProperty FullName
}

if (-not $builtMsi -or -not (Test-Path $builtMsi)) {
    throw "Expected MSI output '$outputName.msi' was not found."
}

New-Item -ItemType Directory -Path $distDir -Force | Out-Null
$finalMsi = Join-Path $distDir "$outputName.msi"
Copy-Item -Path $builtMsi -Destination $finalMsi -Force

$sizeMb = [Math]::Round((Get-Item $finalMsi).Length / 1MB, 1)
Write-Host ""
Write-Host "Installer created successfully:" -ForegroundColor Green
Write-Host "  $finalMsi ($sizeMb MB)" -ForegroundColor Green
