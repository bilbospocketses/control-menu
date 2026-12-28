using ControlMenu.Common.Paths;
using Serilog;

namespace ControlMenu.Modules.Imaging.Services;

/// <summary>
/// One picture a page serves from <see cref="FolderIn"/>, under a random name. A new one takes the
/// place of the one before, and none outlives the page: <see cref="Dispose"/> deletes it, and work
/// that ends only after the page was left publishes nothing. A page that shows two pictures holds
/// two of these.
/// </summary>
public sealed class WebCopy : IDisposable
{
    /// <summary>The address under which the app serves the copies, and nothing else.</summary>
    public const string Address = "/temp";

    /// <summary>What a page says after it saved a file, if <see cref="IsMissing"/>.</summary>
    public const string SavedButMissing =
        "The file is saved. Only this page's own copy of it, for the preview and \"Download Copy\", could not be written.";

    private readonly Lock _lock = new();

    // Ends the backstop below, so that no timer outlives the page.
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private string? _path;

    /// <summary>
    /// Where the copies lie: in the data folder, because the app may not write to the program
    /// folder. What lies beside this folder is not for a browser.
    /// </summary>
    public static string FolderIn(IDataPathResolver paths) => Path.Combine(paths.GetDataRoot(), "temp", "web");

    /// <summary>
    /// The extension for a picture that is served as it is, by the format magick found in it; null for
    /// one that must not be. The app serves the copies itself, and a web server goes by the extension:
    /// something else than a picture would come out as a page of the app.
    /// </summary>
    public static string? ExtensionOf(string? detectedFormat) => detectedFormat?.ToUpperInvariant() switch
    {
        "PNG" => "png",
        "JPEG" or "JPG" => "jpg",
        "GIF" => "gif",
        "WEBP" => "webp",
        "AVIF" => "avif",
        "TIFF" => "tiff",
        "ICO" => "ico",
        "BMP" or "BMP2" or "BMP3" => "bmp",
        _ => null
    };

    /// <summary>The address of the picture; null when there is none.</summary>
    public string? Url { get; private set; }

    /// <summary>Whether the last picture could not be written. The reason is in the log.</summary>
    public bool IsMissing { get; private set; }

    /// <summary>
    /// Never throws for a file that cannot be written: by then the person's own file is mostly
    /// saved, and a page must not call that a failure. It asks <see cref="IsMissing"/>.
    /// </summary>
    /// <param name="extension">Without a dot. The web server goes by it, so it must say what the bytes are.</param>
    public void Publish(IDataPathResolver paths, byte[] bytes, string extension)
    {
        lock (_lock)
        {
            if (_disposed)
                return;

            Delete();
            var path = Path.Combine(FolderIn(paths), $"{Guid.NewGuid():N}.{extension}");
            _path = path; // before the writing, so that half a file is deleted too
            try
            {
                Directory.CreateDirectory(FolderIn(paths));
                File.WriteAllBytes(path, bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Could not write a picture for a page: {Path}", path);
                Delete();
                IsMissing = true;
                return;
            }
            Url = $"{Address}/{Path.GetFileName(path)}";

            // Backstop for a page that is never disposed.
            _ = Task.Delay(TimeSpan.FromMinutes(5), _lifetime.Token)
                .ContinueWith(_ => TryDelete(path), TaskContinuationOptions.OnlyOnRanToCompletion);
        }
    }

    public void Clear()
    {
        lock (_lock)
            Delete();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
            Delete();
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }

    private void Delete()
    {
        if (_path is not null)
            TryDelete(_path);
        _path = null;
        Url = null;
        IsMissing = false;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* best effort; the next start of the app empties the folder */ }
    }
}
