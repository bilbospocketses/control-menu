# Ends with an error if a published folder carries an ASP.NET Core older than the release needs.
# The build is self-contained, so what is in the folder is what people run, whatever is on their computer;
# and global.json lets release.yml take the newest 10.0 SDK of its runner, which may be older than the one
# we tested with.
# Called by .github/workflows/release.yml after the last publish.
#
# Usage: pwsh -NoProfile -File scripts/assert-aspnetcore-version.ps1 <published folder>
#
# A version that cannot be read is never "new enough": whatever keeps it from being read is an error too.

param([string]$PublishDir)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$framework = 'Microsoft.AspNetCore.App'
$least = [version]'10.0.16'
try {
    if (-not $PublishDir) { throw 'Name the published folder.' }
    $file = Join-Path $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublishDir) 'ControlMenu.runtimeconfig.json'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "$file is not there." }

    $text = [System.IO.File]::ReadAllText($file)
    try { $config = ConvertFrom-Json $text -AsHashtable -NoEnumerate }
    catch { throw "$file is no valid JSON." }

    $options = if ($config -is [System.Collections.IDictionary]) { $config['runtimeOptions'] }
    $included = if ($options -is [System.Collections.IDictionary]) { $options['includedFrameworks'] }
    $entries = @($included | Where-Object { $_ -is [System.Collections.IDictionary] -and $_['name'] -ceq $framework })
    if ($entries.Count -ne 1) { throw "$file names $framework $($entries.Count) times under includedFrameworks, not once." }

    $found = $entries[0]['version']
    if ($found -isnot [string] -or -not $found) { throw "$file names no version of $framework." }
    # Three plain numbers. A preview is refused with the rest: it is not what we tested with.
    $version = $null
    if ($found -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z' -or -not [version]::TryParse($found, [ref]$version)) {
        throw "$file names the version '$found' of $framework, which cannot be read."
    }
    if ($version -lt $least) { throw "$file carries $framework $version, older than $least. It must not be released." }

    Write-Output "$framework $version in $file"
}
catch {
    [Console]::Error.WriteLine("assert-aspnetcore-version: $($_.Exception.Message)")
    exit 1
}
