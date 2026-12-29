#!/usr/bin/env pwsh
# Local Velopack pack script. Builds Setup.msi locally without burning
# Trusted Signing quota. Used for fresh-VM smoke iteration.
#
# Usage: pwsh scripts/local-pack.ps1 -Version 1.1.0-beta.1
#
# Steps (all but 3 as in .github/workflows/release.yml):
#   1. dotnet publish of the three projects into publish/, with the version
#   2. scripts/stage-seed.ps1: downloads the bundled tools, checks their
#      SHA-256 and puts them into publish/seed/dependencies/
#   3. scripts/assert-bundled-tools.ps1: stops if one of the six tools (adb,
#      sqlite3, go2rtc, ImageMagick, vtracer, potrace) is not there
#   4. LICENSE and THIRD-PARTY-NOTICES.md go into publish/, then vpk pack
#   5. scripts/msi-default-programfiles.ps1: gives the MSI its default folder
#   6. scripts/assert-notices.ps1: stops if the package lacks the license texts
#      or has a part by others that they do not name
#
# Prerequisites:
#   - Windows and PowerShell 7 (the vendored SDK is run as dotnet.exe)
#   - Internet access on first run (bootstraps vendored .NET 10 SDK, restores
#     the NuGet packages, downloads the bundled tools, installs vpk globally
#     if absent)
#   - ~700MB free disk for the vendored .NET 10 SDK, plus room for the tool
#     downloads, which are kept in scripts/dependencies/cache/
#   - the folder of the global .NET tools (~/.dotnet/tools) on PATH, because
#     vpk is started by name
#
# .NET 10 SDK: auto-vendored to scripts/dependencies/dotnet/10.0.203/
#   on first run by scripts/dependencies/dotnet-install.ps1. Later runs use
#   that copy.
#
# vpk CLI: installed globally via the vendored SDK's dotnet tool install -g, matching
#   ws-scrcpy-web's release.yml pattern (NOT vendored under
#   scripts/dependencies/). Its version is that of the NuGet package Velopack
#   in Directory.Packages.props (scripts/velopack-version.ps1).
#
# Output: Releases/ControlMenu-stable.msi + delta/full nupkgs +
#   releases.stable.json feed (Velopack per-channel naming; this script packs
#   --channel stable). The MSI installs PerMachine to
#   C:\Program Files\ControlMenu\ with a UAC elevation prompt.

param(
    [Parameter(Mandatory)] [string]$Version
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/assert-bundled-tools.ps1"

$repo = Split-Path $PSScriptRoot -Parent
$publishDir = Join-Path $repo 'publish'
$releasesDir = Join-Path $repo 'Releases'

Write-Host "Velopack Phase 1 local pack -- version $Version"
Write-Host ""

# ---------------------------------------------------------------------------
# Resolve vendored .NET 10 SDK
# ---------------------------------------------------------------------------
function Resolve-VendoredDotnet {
    $dotnetVersion = '10.0.203'
    $dotnetDir = Join-Path $repo "scripts/dependencies/dotnet/$dotnetVersion"
    $dotnetExe = Join-Path $dotnetDir 'dotnet.exe'
    if (-not (Test-Path $dotnetExe)) {
        Write-Host "Bootstrapping vendored dotnet $dotnetVersion to $dotnetDir..."
        # Run the VENDORED dotnet-install.ps1 instead of fetching it from dot.net on every run:
        # no network, no MITM/tamper surface, reproducible. The bootstrapper is the toolchain that
        # compiles the shipped binaries, so it gets the same supply-chain discipline as the
        # SHA-pinned fetch-*.ps1 deps.
        # Provenance: https://dot.net/v1/dotnet-install.ps1
        #   SHA-256 6585899aed55ff6ae13dbe1e8c3b878f2d00433520e7efbe250b75db948b7da9, vendored 2026-06-14.
        #   Re-vendor (and update this hash) when adopting a newer SDK bootstrapper.
        $installScript = Join-Path $repo 'scripts/dependencies/dotnet-install.ps1'
        if (-not (Test-Path $installScript)) {
            throw "vendored dotnet-install.ps1 missing at $installScript"
        }
        & $installScript -InstallDir $dotnetDir -Version $dotnetVersion
        if (-not (Test-Path $dotnetExe)) {
            throw "dotnet bootstrap failed: $dotnetExe still absent after install"
        }
        Write-Host "Vendored dotnet $dotnetVersion ready."
    }
    return $dotnetExe
}

# ---------------------------------------------------------------------------
# Resolve vpk (global tool, mirrors ws-scrcpy-web release.yml)
# ---------------------------------------------------------------------------
function Resolve-Vpk {
    param([Parameter(Mandatory)] [string]$dotnetExe)
    $vpkVersion = pwsh -NoProfile -File "$PSScriptRoot/velopack-version.ps1"
    if ($LASTEXITCODE -ne 0) { throw "The version of vpk could not be read (exit $LASTEXITCODE)" }
    $listed = & $dotnetExe tool list -g
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool list failed (exit $LASTEXITCODE)" }
    $listed = $listed | Select-String -Pattern "^vpk\s+$([regex]::Escape($vpkVersion))\s"
    if (-not $listed) {
        Write-Host "Installing vpk $vpkVersion globally (matches the Velopack NuGet pin)..."
        # Uninstall any older vpk first to avoid version conflict
        & $dotnetExe tool uninstall -g vpk 2>$null | Out-Null
        # Source-pinned to nuget.org + signature-validated via the repo nuget.config
        # (audit #15: nuget.org-only source + signatureValidationMode=require).
        & $dotnetExe tool install -g vpk --version $vpkVersion --configfile (Join-Path $PSScriptRoot '..\nuget.config')
        if ($LASTEXITCODE -ne 0) { throw "vpk install failed (exit $LASTEXITCODE)" }
        Write-Host "vpk $vpkVersion installed."
    }
    return 'vpk'
}

# ---------------------------------------------------------------------------
# Clean output dirs
# ---------------------------------------------------------------------------
Write-Host "Cleaning publish + Releases dirs..."
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
if (Test-Path $releasesDir) { Remove-Item -Recurse -Force $releasesDir }

# ---------------------------------------------------------------------------
# Publish all three projects via vendored dotnet
# ---------------------------------------------------------------------------
$dotnetExe = Resolve-VendoredDotnet

Write-Host "Publishing ControlMenu.exe (Blazor Server host)..."
& $dotnetExe publish "$repo/src/ControlMenu/ControlMenu.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $publishDir `
    -p:PublishSingleFile=false `
    /p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "ControlMenu publish failed (exit $LASTEXITCODE)" }

Write-Host "Publishing ControlMenuLauncher.exe (Velopack supervisor)..."
& $dotnetExe publish "$repo/src/ControlMenuLauncher/ControlMenuLauncher.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $publishDir `
    -p:PublishSingleFile=false `
    /p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "ControlMenuLauncher publish failed (exit $LASTEXITCODE)" }

Write-Host "Publishing ControlMenuTray.exe (Phase 1 stub)..."
& $dotnetExe publish "$repo/src/ControlMenuTray/ControlMenuTray.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $publishDir `
    -p:PublishSingleFile=false `
    /p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "ControlMenuTray publish failed (exit $LASTEXITCODE)" }

# ---------------------------------------------------------------------------
# Bundled tools -- after the publish steps, because publish/ is deleted above.
# A throw in either line stops the pack.
# ---------------------------------------------------------------------------
Write-Host "Staging the bundled tools..."
& "$PSScriptRoot/stage-seed.ps1"
Assert-CmBundledTools -StageRoot (Join-Path $publishDir 'seed/dependencies')
Copy-Item "$repo/LICENSE", "$repo/THIRD-PARTY-NOTICES.md" $publishDir

# ---------------------------------------------------------------------------
# vpk pack -- PerMachine MSI, matching ws-scrcpy-web release.yml:99-110
# ---------------------------------------------------------------------------
Resolve-Vpk -DotnetExe $dotnetExe | Out-Null

Write-Host "Running vpk pack..."
vpk pack `
    --packId ControlMenu `
    --packVersion $Version `
    --packDir $publishDir `
    --mainExe ControlMenuLauncher.exe `
    --packTitle "Control Menu" `
    --packAuthors "bilbospocketses" `
    --channel stable `
    --icon "$repo/src/ControlMenu/wwwroot/favicon.ico" `
    --msi `
    --instLocation PerMachine `
    -o $releasesDir
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed (exit $LASTEXITCODE)" }

# Each in a pwsh of its own, as in the release build.
$msi = Join-Path $releasesDir 'ControlMenu-stable.msi'
pwsh -NoProfile -File "$PSScriptRoot/msi-default-programfiles.ps1" $msi
if ($LASTEXITCODE -ne 0) { throw "The MSI could not be given its default folder (exit $LASTEXITCODE)" }
pwsh -NoProfile -File "$PSScriptRoot/msi-default-programfiles.ps1" $msi -Check
if ($LASTEXITCODE -ne 0) { throw "The MSI has not got its default folder (exit $LASTEXITCODE)" }
pwsh -NoProfile -File "$PSScriptRoot/assert-notices.ps1" (Join-Path $releasesDir "ControlMenu-$Version-stable-full.nupkg")
if ($LASTEXITCODE -ne 0) { throw "The license texts are not right (exit $LASTEXITCODE)" }

Write-Host ""
Write-Host "Pack complete. Output in: $releasesDir"
Get-ChildItem $releasesDir | Format-Table Name, Length -AutoSize
