using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Pages;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// The copy Image Resize puts under /temp is served by the app itself, and the web server goes by
/// its extension. So that comes from what the picture is, never from the name it was given.
/// </summary>
public class ImageResizeWebCopyTests : ClosedPageContext, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-resize-copy", Guid.NewGuid().ToString("N"));
    private readonly Mock<IImageService> _images = new();

    public ImageResizeWebCopyTests()
    {
        Directory.CreateDirectory(_root);
        Services.AddSingleton(_images.Object);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("hasFileSystemAccess", _ => true).SetResult(false);

        _images.Setup(s => s.ResizeAsync(It.IsAny<byte[]>(), It.IsAny<ResizeOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([9, 9]);
    }

    void IDisposable.Dispose()
    {
        base.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private IRenderedComponent<ImageResize> Resize(string name, string format)
    {
        _images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(4, 4, format, false, 3));
        var source = Path.Combine(_root, name);
        File.WriteAllBytes(source, [1, 2, 3]);

        var cut = Render<ImageResize>();
        cut.Find("input[type=text]").Change(source);
        cut.FindAll("input[type=radio]")[1].Change(ResizeMode.Percentage.ToString());
        cut.Find("button.btn-primary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".download-panel code, .error-panel").Count > 0);
        Assert.Empty(cut.FindAll(".error-panel").Select(e => e.TextContent.Trim()));
        return cut;
    }

    [Theory]
    [InlineData("x.html", "PNG", ".png")]
    [InlineData("x.html", "JPEG", ".jpg")]
    [InlineData("x.svg", "GIF", ".gif")]
    [InlineData("x.js", "BMP3", ".bmp")]
    [InlineData("photo.jpg", "WEBP", ".webp")]
    [InlineData("photo.jpg", "TIFF", ".tiff")]
    [InlineData("photo.jpg", "AVIF", ".avif")]
    [InlineData("photo", "ICO", ".ico")]
    [InlineData("photo.svg", "SVG", ".png")]
    [InlineData("photo.html", "SOMETHING", ".png")]
    public void WebCopy_IsNamedByWhatThePictureIs(string name, string format, string extension)
    {
        var cut = Resize(name, format);

        var url = cut.Find("a.btn-pill-success").GetAttribute("href")!;
        Assert.StartsWith("/temp/", url);
        Assert.Equal(extension, Path.GetExtension(url));
        Assert.Equal(Path.GetFileName(url), Path.GetFileName(Assert.Single(Directory.GetFiles(Path.Combine(_root, "temp", "web")))));
        if (new FileExtensionContentTypeProvider().TryGetContentType(url, out var type))
            Assert.StartsWith("image/", type);
    }

    [Fact]
    public void SavedFile_KeepsThePersonsName()
    {
        var cut = Resize("x.html", "PNG");

        Assert.Equal(Path.Combine(_root, "x-resized.html"), cut.Find(".download-panel code").TextContent);
        Assert.Equal("x-resized.html", cut.Find("a.btn-pill-success").GetAttribute("download"));
    }
}
