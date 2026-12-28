# Checks that the six bundled tools are staged, so that no MSI is packed without them.
# Defines the function only; dot-sourced by scripts/local-pack.ps1.

function Assert-CmBundledTools {
    param(
        # publish/seed/dependencies, where scripts/stage-seed.ps1 puts the tools
        [Parameter(Mandatory)] [string]$StageRoot
    )

    # Folder and file name as each scripts/dependencies/fetch-*.ps1 stages them.
    $tools = [ordered]@{
        'adb'         = 'platform-tools/adb.exe'
        'sqlite3'     = 'sqlite3/sqlite3.exe'
        'go2rtc'      = 'go2rtc/go2rtc.exe'
        'ImageMagick' = 'magick/magick.exe'
        'vtracer'     = 'vtracer/vtracer.exe'
        'potrace'     = 'potrace/potrace.exe'
    }

    $missing = foreach ($name in $tools.Keys) {
        $file = Join-Path $StageRoot $tools[$name]
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { "  ${name}: $file" }
    }
    if ($missing) {
        throw "Bundled tools are missing, so nothing is packed:`n$($missing -join "`n")"
    }
}
