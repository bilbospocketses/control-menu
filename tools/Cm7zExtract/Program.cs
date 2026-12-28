// Build-time .7z extractor using the bundled SharpCompress library — replaces the previously
// vendored 7zr.exe. It is the app's own ArchiveExtractor (compiled in, see the .csproj), so
// build-time and runtime extraction are the same, with the same zip-slip guard.
// Invoked by scripts/dependencies/_Fetcher.ps1 (Expand-Cm7z): `Cm7zExtract <archive.7z> <destDir>`.
using ControlMenu.Services.Archive;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: Cm7zExtract <archive.7z> <destDir>");
    return 2;
}

try
{
    new ArchiveExtractor().Extract(args[0], args[1]);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"7z extraction failed for '{args[0]}': {ex.Message}");
    return 1;
}
