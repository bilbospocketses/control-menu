# Ends with an error if the finished package lacks the license texts, or has a part by others that
# THIRD-PARTY-NOTICES.md does not name.
# Called by .github/workflows/release.yml and scripts/local-pack.ps1 on the full nupkg. The MSI is made from the
# same folder in the same pack.
#
# Usage: pwsh -NoProfile -File scripts/assert-notices.ps1 <full nupkg>
#
# What it looks for in THIRD-PARTY-NOTICES.md: the name of each package in the *.deps.json files as a cell of a
# table, and the path of each folder in seed/dependencies and wwwroot/lib.

param([string]$Package)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$app = 'lib/app/'
$zip = $null

function Read-Bytes($entry) {
    $from = $entry.Open()
    $to = [System.IO.MemoryStream]::new()
    try { $from.CopyTo($to); return , $to.ToArray() }
    finally { $from.Dispose(); $to.Dispose() }
}

try {
    if (-not $Package) { throw 'Name the package.' }
    $file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Package)
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "$file is not there." }
    $zip = [System.IO.Compression.ZipFile]::OpenRead($file)

    $repo = Split-Path $PSScriptRoot -Parent
    foreach ($name in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
        $entry = $zip.GetEntry("$app$name")
        if ($null -eq $entry) { throw "$file has no $name." }
        if ($entry.Length -eq 0) { throw "$name in $file is empty." }
        $ours = [System.IO.File]::ReadAllBytes((Join-Path $repo $name))
        if ([Convert]::ToBase64String((Read-Bytes $entry)) -cne [Convert]::ToBase64String($ours)) {
            throw "$name in $file is not the one of the repo."
        }
    }

    $notices = [System.IO.File]::ReadAllText((Join-Path $repo 'THIRD-PARTY-NOTICES.md'))
    $missing = [System.Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)

    $lists = @($zip.Entries | Where-Object { $_.FullName -clike "$app*.deps.json" })
    if ($lists.Count -eq 0) { throw "$file has no list of its packages (*.deps.json)." }
    foreach ($list in $lists) {
        $json = [System.Text.Encoding]::UTF8.GetString((Read-Bytes $list)).TrimStart([char]0xFEFF)
        $libraries = (ConvertFrom-Json $json -AsHashtable)['libraries']
        foreach ($library in $libraries.Keys) {
            # Our own projects are no parts by others.
            if ($libraries[$library]['type'] -ceq 'project') { continue }
            $name = ($library -split '/')[0] -creplace '\Aruntimepack\.', ''
            if (-not $notices.Contains("| $name |", [StringComparison]::Ordinal)) { [void]$missing.Add($name) }
        }
    }

    foreach ($root in 'seed/dependencies/', 'wwwroot/lib/') {
        $folders = @($zip.Entries.FullName | Where-Object { $_.StartsWith("$app$root", [StringComparison]::Ordinal) } |
            ForEach-Object { ($_.Substring("$app$root".Length) -split '/')[0] } | Sort-Object -Unique)
        if ($folders.Count -eq 0) { throw "$file has nothing in $root." }
        foreach ($folder in $folders) {
            if (-not $notices.Contains("``$root$folder``", [StringComparison]::Ordinal)) { [void]$missing.Add("$root$folder") }
        }
    }
    if ($missing.Count -gt 0) { throw "THIRD-PARTY-NOTICES.md does not name: $($missing -join ', ')" }

    Write-Output "$file has the license texts, and each part in it is named"
}
catch {
    [Console]::Error.WriteLine("assert-notices: $($_.Exception.Message)")
    exit 1
}
finally {
    if ($null -ne $zip) { $zip.Dispose() }
}
