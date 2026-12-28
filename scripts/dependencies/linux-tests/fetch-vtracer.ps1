# Fetches vtracer (Linux x64) from the maker's GitHub release, verifies SHA-256,
# and puts it at scripts/dependencies/cache/vtracer-linux/vtracer, where the
# imaging tests look for it on Linux. Nothing is installed on the system.
#
# FOR THE TESTS ONLY. It lies in a folder of its own because stage-seed.ps1 runs
# every fetch-*.ps1 directly in scripts/dependencies/ and ships the result. This
# one must never go into the Windows package.
#
# Run: pwsh scripts/dependencies/linux-tests/fetch-vtracer.ps1

. "$PSScriptRoot/../_Fetcher.ps1"

# ---- Pinned constants (bump together, and with ../fetch-vtracer.ps1) --------
$Version = '0.6.4'
$Url     = "https://github.com/visioncortex/vtracer/releases/download/$Version/vtracer-x86_64-unknown-linux-musl.tar.gz"
# The maker publishes no checksum or signature for this file. This is the hash of
# our own first download (2026-12-25): it shows that the file has not changed
# since, not that the maker vouches for it.
$Sha256  = '9290ba0c90e224d6d212836dff5491407c1718bcb72f80b2b5a4a01816df5e40'
# ----------------------------------------------------------------------------

Write-Host "[fetch-vtracer, Linux] vtracer v$Version"
$cache   = Get-CmCacheDir -Name 'vtracer-linux' -Version $Version
$archive = Join-Path $cache 'vtracer.tar.gz'
$target  = Split-Path -Parent $cache

Invoke-CmDownload -Url $Url -DestFile $archive -ExpectedSha256 $Sha256

# The archive holds one file, vtracer, already marked as a program.
Write-Host "  extracting : $archive -> $target"
tar -xzf $archive -C $target vtracer
if ($LASTEXITCODE -ne 0) { throw "tar could not extract vtracer from $archive (exit $LASTEXITCODE)" }
Write-Host "  ready      : $(Join-Path $target 'vtracer')"
