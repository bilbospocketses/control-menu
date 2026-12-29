# Prints the version of the NuGet package `Velopack` in Directory.Packages.props. The packer (vpk) is
# installed in the same version, so that the two never drift apart: the number stands in that file only.
# Called by .github/workflows/release.yml and scripts/local-pack.ps1.
#
# Usage: pwsh -NoProfile -File scripts/velopack-version.ps1 [<props file>]

param([string]$PropsFile = (Join-Path $PSScriptRoot '../Directory.Packages.props'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    $file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PropsFile)
    $props = [xml]([System.IO.File]::ReadAllText($file))
    $version = $props.SelectSingleNode("//PackageVersion[@Include='Velopack']/@Version")
    if ($null -eq $version -or -not $version.Value) { throw "$file names no version of Velopack." }

    Write-Output $version.Value
}
catch {
    [Console]::Error.WriteLine("velopack-version: $($_.Exception.Message)")
    exit 1
}
