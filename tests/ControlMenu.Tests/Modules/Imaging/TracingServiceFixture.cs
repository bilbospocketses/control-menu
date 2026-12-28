using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// xUnit collection fixture for the tracing integration tests: a real <see cref="TracingService"/>
/// that runs the real magick, potrace and vtracer (which ones, on which system:
/// <see cref="PictureTools"/>). Otherwise like <see cref="ImageServiceFixture"/>.
/// </summary>
public sealed class TracingServiceFixture : IDisposable
{
    public TracingService Service { get; }

    internal PictureTools Tools { get; }

    /// <summary>Absolute path to the temp data root all fixture paths hang off of.</summary>
    public string TempRoot { get; }

    public TracingServiceFixture()
    {
        TempRoot = Path.Combine(Path.GetTempPath(), "cm-tracing-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempRoot);

        Tools = new PictureTools(TempRoot, "magick", "vtracer", "potrace");
        Service = new TracingService(new CommandExecutor(), Tools, new TestPathResolver(TempRoot));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(TempRoot))
                Directory.Delete(TempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup; a held file handle shouldn't fail the suite.
        }
    }
}

[CollectionDefinition(nameof(TracingServiceCollection))]
public class TracingServiceCollection : ICollectionFixture<TracingServiceFixture>
{
}
