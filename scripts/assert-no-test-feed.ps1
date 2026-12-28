# Ends with an error if the ControlMenu.dll of a published folder carries a test feed: a build made with
# -p:CmUpdateFeed=... looks for updates there instead of on GitHub, and must never be released.
# Called by .github/workflows/release.yml right before the pack.
# scripts/local-pack.ps1 does not call it: the test builds it packs have a feed on purpose.
#
# Usage: pwsh -NoProfile -File scripts/assert-no-test-feed.ps1 <published folder>
#
# "Not found" is never "no feed": whatever keeps the file from being read is an error too.

param([string]$PublishDir)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$key = 'CmUpdateFeed'
$stream = $null
$pe = $null
try {
    if (-not $PublishDir) { throw 'Name the published folder.' }
    $file = Join-Path $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublishDir) 'ControlMenu.dll'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "$file is not there." }

    # Only read, not loaded: a loaded file would stay locked before the pack. And not searched for a text:
    # the key is in the code of every build.
    $stream = [System.IO.File]::OpenRead($file)
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try { $hasMetadata = $pe.HasMetadata }
    catch [System.BadImageFormatException] { $hasMetadata = $false }
    if (-not $hasMetadata) { throw "$file is no .NET assembly." }

    $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    if (-not $metadata.IsAssembly) { throw "$file is no .NET assembly." }
    $assembly = $metadata.GetAssemblyDefinition()
    $name = $metadata.GetString($assembly.Name)
    if ($name -cne 'ControlMenu') { throw "$file is the assembly $name and not ControlMenu." }

    $feeds = @(foreach ($handle in $assembly.GetCustomAttributes()) {
        $attribute = $metadata.GetCustomAttribute($handle)
        if ($attribute.Constructor.Kind -ne [System.Reflection.Metadata.HandleKind]::MemberReference) { continue }
        $constructor = $metadata.GetMemberReference([System.Reflection.Metadata.MemberReferenceHandle]$attribute.Constructor)
        if ($constructor.Parent.Kind -ne [System.Reflection.Metadata.HandleKind]::TypeReference) { continue }
        $type = $metadata.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$constructor.Parent)
        if ($metadata.GetString($type.Namespace) -cne 'System.Reflection' -or
            $metadata.GetString($type.Name) -cne 'AssemblyMetadataAttribute') { continue }

        # Two texts, the key and the value, behind a mark that is always 1.
        $values = $metadata.GetBlobReader($attribute.Value)
        if ($values.ReadUInt16() -ne 1) { throw "$file has an attribute that cannot be read." }
        if ($values.ReadSerializedString() -eq $key) { "'$($values.ReadSerializedString())'" }
    })
    if ($feeds.Count -gt 0) {
        throw "$file carries the test feed $($feeds -join ', ') ($key). It must not be released."
    }

    Write-Output "No test feed in $file"
}
catch {
    [Console]::Error.WriteLine("assert-no-test-feed: $($_.Exception.Message)")
    exit 1
}
finally {
    if ($pe) { $pe.Dispose() }
    if ($stream) { $stream.Dispose() }
}
