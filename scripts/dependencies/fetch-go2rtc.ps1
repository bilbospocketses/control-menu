# Fetches go2rtc (Windows x64) from the AlexxIT GitHub release, verifies
# SHA-256, stages into publish/seed/dependencies/go2rtc/.
#
# Note: go2rtc ships go2rtc_win64.zip whose archive root contains the
# go2rtc.exe binary directly (no nested versioned dir).

. "$PSScriptRoot\_Fetcher.ps1"

# ---- Pinned constants (bump together) --------------------------------------
# At least 1.9.12: Go2RtcService does not start an older one.
$Version = '1.9.14'
$Url     = "https://github.com/AlexxIT/go2rtc/releases/download/v$Version/go2rtc_win64.zip"
$Sha256  = 'dd4167d75cb04abe618855b7c71f8658bd009f60c1a71835d134d2c11c939907'
# The go2rtc.exe inside the zip. The same value is Go2RtcService.BundledSha256, which the app
# checks when it replaces an old go2rtc with this one.
$ExeSha256 = '923d57252e8139a69c52e4acc1e399a640244a8ef457fd9b7267a25847d68f8c'
# ----------------------------------------------------------------------------

Write-Host "[fetch-go2rtc] go2rtc v$Version"
$cache = Get-CmCacheDir -Name 'go2rtc' -Version $Version
$zip = Join-Path $cache 'go2rtc.zip'
$extract = Join-Path $cache 'extract'

Invoke-CmDownload -Url $Url -DestFile $zip -ExpectedSha256 $Sha256
if (-not (Test-Path (Join-Path $extract 'go2rtc.exe'))) {
    Expand-CmZip -Archive $zip -DestDir $extract
}
$actual = (Get-FileHash -Algorithm SHA256 -Path (Join-Path $extract 'go2rtc.exe')).Hash
if ($actual -ne $ExeSha256) { throw "go2rtc.exe SHA256 mismatch: expected $ExeSha256, got $actual" }

Copy-CmStage -From $extract -LeafName 'go2rtc'
