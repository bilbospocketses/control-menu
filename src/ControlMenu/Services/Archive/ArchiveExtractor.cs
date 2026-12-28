using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace ControlMenu.Services.Archive;

public sealed class ArchiveExtractor : IArchiveExtractor
{
    /// <summary>SharpCompress refuses an LZMA2 archive that needs more than 64 MiB of dictionary. ImageMagick's
    /// portable .7z asks for 256 MiB, so that is the limit here. The memory grows only as far as an archive needs it.
    /// The setting is one for the whole process, and this class is the only one that uses the library: set here,
    /// it stands before the first archive is opened, whoever makes the extractor.</summary>
    static ArchiveExtractor() => DictionarySizeLimits.Lzma2 = 256L * 1024 * 1024;

    public void Extract(string archivePath, string destDir)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        ArgumentNullException.ThrowIfNull(destDir);

        Directory.CreateDirectory(destDir);
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(archivePath, destDir, overwriteFiles: true);
        }
        else if (archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            using var fs = File.OpenRead(archivePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, destDir, overwriteFiles: true);
        }
        else if (archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = SevenZipArchive.OpenArchive(archivePath, new ReaderOptions());
            var opts = new ExtractionOptions { ExtractFullPath = true, Overwrite = true };
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory || entry.Key is null)
                    continue;
                if (!IsWithinRoot(destDir, entry.Key))
                    throw new InvalidOperationException(
                        $"Archive entry '{entry.Key}' would extract outside the destination directory.");
                entry.WriteToDirectory(destDir, opts);
            }
        }
        else
        {
            throw new NotSupportedException($"Unsupported archive type: {archivePath}");
        }
    }

    /// <summary>Returns true when <paramref name="entryKey"/> resolves to a path that is a
    /// descendant of <paramref name="destDir"/>; guards against zip-slip attacks. A backslash is a
    /// slash on every system, because the extractor may read it as one.</summary>
    internal static bool IsWithinRoot(string destDir, string entryKey)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, entryKey.Replace('\\', '/')));
        return full.StartsWith(root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
