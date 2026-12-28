using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Pages;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// The picture Magic Wand shows for the click is the person's own file, and the app serves it. So it is
/// served only as one of the kinds of picture a browser knows, whatever the file is or is called.
/// </summary>
[Collection(nameof(ImageServiceCollection))]
public class MagicWandSourceTests : ClosedPageContext, IDisposable
{
    private static readonly byte[] Source = [1, 2, 3];
    private static readonly byte[] AsPng = TestImages.CreatePng(16, 16);

    private readonly ImageServiceFixture _fx;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-wand-source", Guid.NewGuid().ToString("N"));
    private readonly string _copies;

    public MagicWandSourceTests(ImageServiceFixture fx)
    {
        _fx = fx;
        Directory.CreateDirectory(_root);
        _copies = Path.Combine(_root, "temp", "web");
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));
        Services.AddSingleton<IJSRuntime>(new StandInBrowser());
    }

    public new void Dispose()
    {
        base.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private IRenderedComponent<MagicWand> Open(IImageService images, string name, byte[] bytes)
    {
        Services.AddSingleton(images);
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        var cut = Render<MagicWand>();
        cut.Find("input[type=text]").Change(path);
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image, .error-panel").Count > 0);
        return cut;
    }

    private static IImageService Detecting(string format)
    {
        var images = new Mock<IImageService>();
        images.Setup(s => s.GetInfoAsync(Source, It.IsAny<CancellationToken>())).ReturnsAsync(new ImageInfo(16, 16, format, false, 3));
        images.Setup(s => s.ConvertFormatAsync(Source, "PNG", It.IsAny<ConvertFormatOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(AsPng);
        return images.Object;
    }

    private (string Extension, byte[] Bytes) Served(IRenderedComponent<MagicWand> cut)
    {
        Assert.Empty(cut.FindAll(".error-panel").Select(e => e.TextContent.Trim()));
        var address = cut.Find("img.wand-image").GetAttribute("src")!;
        var file = Assert.Single(Directory.GetFiles(_copies));
        Assert.Equal($"/temp/{Path.GetFileName(file)}", address);
        return (Path.GetExtension(address), File.ReadAllBytes(file));
    }

    [Theory]
    [InlineData("PNG", ".png")]
    [InlineData("JPEG", ".jpg")]
    [InlineData("GIF", ".gif")]
    [InlineData("WEBP", ".webp")]
    [InlineData("AVIF", ".avif")]
    [InlineData("TIFF", ".tiff")]
    [InlineData("BMP3", ".bmp")]
    public void AKnownKindOfPicture_IsServedAsItIs(string format, string extension)
    {
        var served = Served(Open(Detecting(format), "x.html", Source));

        Assert.Equal(extension, served.Extension);
        Assert.Equal(Source, served.Bytes);
    }

    [Theory]
    [InlineData("HEIC")]
    [InlineData("HTML")]
    [InlineData("SOMETHING")]
    public void AnythingElse_IsTurnedIntoAPngFirst(string format)
    {
        var served = Served(Open(Detecting(format), "photo.png", Source));

        Assert.Equal(".png", served.Extension);
        Assert.Equal(AsPng, served.Bytes);
    }

    [Theory]
    [InlineData("SVG")]
    [InlineData("MSVG")]
    public void AnSvg_IsRefused_AndThePageSaysWhatToDo(string format) =>
        AssertRefused(Open(Detecting(format), "logo.png", Source));

    /// <summary>With the real ImageMagick: this is what it takes such a file for.</summary>
    [Fact]
    public void ARealSvgNamedPng_IsNeverServedAsAnSvg() => AssertRefused(Open(_fx.Service, "logo.png",
        """<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16"><rect width="16" height="16" fill="red"/></svg>"""u8.ToArray()));

    private void AssertRefused(IRenderedComponent<MagicWand> cut)
    {
        Assert.Empty(Directory.Exists(_copies) ? Directory.GetFiles(_copies) : []);
        Assert.Empty(cut.FindAll("img.wand-image"));
        Assert.Empty(cut.FindAll("button.btn-primary"));
        Assert.Contains("SVG Rasterize", cut.Find(".error-panel").TextContent);
    }
}
