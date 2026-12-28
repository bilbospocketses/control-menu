using System.Globalization;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// xUnit collection fixture for the imaging integration tests: a real <see cref="ImageService"/>
/// that runs the real magick (which one, on which system: <see cref="PictureTools"/>) through the
/// real <see cref="CommandExecutor"/>, in a folder of its own.
///
/// The resolver INTERFACE is substituted, not the production <see cref="DependencyPathResolver"/>
/// reused, because that one reads the process-global <c>DepsRootHolder.Path</c> and
/// <c>ImagingModule</c>'s static capture of it, which a test cannot change without reaching into
/// every other test.
/// </summary>
public sealed class ImageServiceFixture : IDisposable
{
    public ImageService Service { get; }

    internal PictureTools Tools { get; }

    /// <summary>Absolute path to the temp data root all fixture paths hang off of.</summary>
    public string TempRoot { get; }

    public ImageServiceFixture()
    {
        TempRoot = Path.Combine(Path.GetTempPath(), "cm-imaging-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempRoot);

        Tools = new PictureTools(TempRoot, "magick");
        Service = new ImageService(new CommandExecutor(), Tools, new TestPathResolver(TempRoot));
    }

    /// <summary>One pixel of a finished picture, 0 to 255 each, read by magick itself.</summary>
    public async Task<(int Red, int Green, int Blue, int Alpha)> PixelAsync(byte[] picture, int x, int y)
    {
        var channels = string.Join(' ', "rgba".Select(c => $"%[fx:round(255*p{{{x},{y}}}.{c})]"));
        var values = (await IdentifyAsync(picture, channels)).Split(' ')
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return (values[0], values[1], values[2], values[3]);
    }

    /// <summary>What magick says about a finished picture, for the given -format.</summary>
    public async Task<string> IdentifyAsync(byte[] picture, string format) =>
        (await Tools.MagickAsync("identify", "-format", format, await Tools.WriteAsync(picture))).StandardOutput.Trim();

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

[CollectionDefinition(nameof(ImageServiceCollection))]
public class ImageServiceCollection : ICollectionFixture<ImageServiceFixture>
{
}
