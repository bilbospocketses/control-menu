using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Pages;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// Without the File System Access API there is no save dialog, and the six imaging pages write
/// next to the source file. None of them may write over a file that is already there: each test
/// puts one where the output would go and asserts that it is untouched and that the output, the
/// path shown and the download name carry a number instead.
/// </summary>
public class SaveBesideSourceTests : BunitContext, IDisposable
{
    private static readonly byte[] Output = [9, 9, 9, 9];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-beside-tests", Guid.NewGuid().ToString("N"));
    private readonly string _pictures;
    private readonly Mock<IImageService> _images = new();
    private readonly Mock<ITracingService> _tracing = new();

    public SaveBesideSourceTests()
    {
        _pictures = Path.Combine(_root, "pictures");
        Directory.CreateDirectory(_pictures);

        Services.AddSingleton(_images.Object);
        Services.AddSingleton(_tracing.Object);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));

        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("hasFileSystemAccess", _ => true).SetResult(false);
    }

    private string Picture(string name, byte[] bytes)
    {
        var path = Path.Combine(_pictures, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private void AssertSavedAs<TPage>(IRenderedComponent<TPage> cut, string existing, byte[] existingBytes, string expectedName)
        where TPage : IComponent
    {
        // An error ends the run as well; say which one instead of waiting for a result.
        cut.WaitForStateOrHung(() => cut.FindAll(".download-panel code, .error-panel").Count > 0);
        Assert.Empty(cut.FindAll(".error-panel").Select(e => e.TextContent.Trim()));

        Assert.Equal(existingBytes, File.ReadAllBytes(existing));
        var expected = Path.Combine(_pictures, expectedName);
        Assert.Equal(Output, File.ReadAllBytes(expected));
        Assert.Equal(expected, cut.Find(".download-panel code").TextContent);
        Assert.Equal(expectedName, cut.Find("a.btn-pill-success").GetAttribute("download"));
    }

    [Fact]
    public void FormatConverter_ToTheSameFormat_LeavesTheOriginalAlone()
    {
        var source = Picture("photo.png", [1, 2, 3]);
        _images.Setup(s => s.ConvertFormatAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<ConvertFormatOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Output);

        var cut = Render<FormatConverter>();
        cut.Find("input[type=text]").Change(source);
        cut.Find("button.btn-primary").Click(); // PNG is the default target

        AssertSavedAs(cut, source, [1, 2, 3], "photo (1).png");
    }

    [Fact]
    public void IconConverter_LeavesAnExistingIconAlone()
    {
        var source = Picture("logo.png", [1, 2, 3]);
        var existing = Picture("logo.ico", [7, 7]);
        _images.Setup(s => s.ConvertToIcoAsync(It.IsAny<byte[]>(), It.IsAny<int[]>(), It.IsAny<IcoOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Output);

        var cut = Render<IconConverter>();
        cut.Find("input[type=text]").Change(source);
        cut.Find("button.btn-primary").Click();

        AssertSavedAs(cut, existing, [7, 7], "logo (1).ico");
    }

    [Fact]
    public void ImageResize_LeavesAnExistingResultAlone()
    {
        var source = Picture("photo.jpg", [1, 2, 3]);
        var existing = Picture("photo-resized.jpg", [7, 7]);
        _images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "JPEG", false, 256));
        _images.Setup(s => s.ResizeAsync(It.IsAny<byte[]>(), It.IsAny<ResizeOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Output);

        var cut = Render<ImageResize>();
        cut.Find("input[type=text]").Change(source);
        cut.WaitForStateOrHung(() => cut.FindAll(".info-line").Count > 0); // the picture's size is read first
        cut.FindAll("input[type=number]")[0].Change("8");
        cut.FindAll("input[type=number]")[1].Change("8");
        cut.Find("button.btn-primary").Click();

        AssertSavedAs(cut, existing, [7, 7], "photo-resized (1).jpg");
    }

    [Fact]
    public void MagicWand_LeavesAnExistingResultAlone()
    {
        // The live preview cannot decode this; Apply needs only the seed and the mocked service.
        var source = Picture("photo.png", [1, 2, 3]);
        var existing = Picture("photo-nobg.png", [7, 7]);
        _images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));
        _images.Setup(s => s.RemoveBackgroundAsync(It.IsAny<byte[]>(), It.IsAny<BackgroundRemoveOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Output);
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true).SetResult(new ElementRect(16, 16, 16, 16));

        var cut = Render<MagicWand>();
        cut.Find("input[type=text]").Change(source);
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        cut.WaitForStateOrHung(() => cut.FindAll(".error-panel").Count > 0); // the preview has failed
        cut.Find("button.btn-primary").Click();

        AssertSavedAs(cut, existing, [7, 7], "photo-nobg (1).png");
    }

    [Fact]
    public void SvgRasterize_LeavesAnExistingPictureAlone()
    {
        var source = Picture("logo.svg", [1, 2, 3]);
        var existing = Picture("logo.png", [7, 7]);
        _images.Setup(s => s.RasterizeSvgAsync(It.IsAny<byte[]>(), It.IsAny<RasterizeOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Output);

        var cut = Render<SvgRasterize>();
        cut.Find("input[type=text]").Change(source);
        cut.Find("button.btn-primary").Click();

        AssertSavedAs(cut, existing, [7, 7], "logo (1).png");
    }

    [Fact]
    public void Tracing_LeavesAnExistingSvgAlone()
    {
        var source = Picture("logo.png", [1, 2, 3]);
        var existing = Picture("logo.svg", [7, 7]);
        _tracing.Setup(s => s.TraceColorAsync(It.IsAny<byte[]>(), It.IsAny<TraceColorOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(Output);

        var cut = Render<Tracing>();
        cut.Find("input[type=text]").Change(source);
        cut.Find("button.btn-primary").Click();

        AssertSavedAs(cut, existing, [7, 7], "logo (1).svg");
    }

    [Fact]
    public void AFreeNameIsUsedAsItIs_AndNumbersCountUpPastTheTakenOnes()
    {
        var source = Picture("logo.svg", [1, 2, 3]);
        _images.Setup(s => s.RasterizeSvgAsync(It.IsAny<byte[]>(), It.IsAny<RasterizeOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Output);
        var cut = Render<SvgRasterize>();
        cut.Find("input[type=text]").Change(source);

        string? lastLink = null;
        for (var run = 0; run < 3; run++)
        {
            cut.Find("button.btn-primary").Click();
            // Every run publishes its download copy under a new name, so a new link ends it.
            cut.WaitForStateOrHung(() =>
                cut.FindAll("a.btn-pill-success").FirstOrDefault()?.GetAttribute("href") is { } link && link != lastLink);
            lastLink = cut.Find("a.btn-pill-success").GetAttribute("href");
        }

        Assert.Equal(["logo (1).png", "logo (2).png", "logo.png", "logo.svg"],
            Directory.GetFiles(_pictures).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    public new void Dispose()
    {
        base.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }
}
