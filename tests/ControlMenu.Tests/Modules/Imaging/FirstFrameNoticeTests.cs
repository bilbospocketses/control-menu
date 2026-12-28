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

/// <summary>A page that used one picture of several says so with its result, and only then.</summary>
public class FirstFrameNoticeTests : ClosedPageContext, IDisposable
{
    private const string Notice = "Only the first of 3 frames was used.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-frame-notice", Guid.NewGuid().ToString("N"));
    private readonly string _source;
    private readonly Mock<IImageService> _images = new();
    private readonly Mock<ITracingService> _tracing = new();

    public FirstFrameNoticeTests()
    {
        Directory.CreateDirectory(_root);
        _source = Path.Combine(_root, "moving.gif");
        File.WriteAllBytes(_source, [1, 2, 3]);

        Services.AddSingleton(_images.Object);
        Services.AddSingleton(_tracing.Object);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("hasFileSystemAccess", _ => true).SetResult(false);
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true).SetResult(new ElementRect(16, 16, 16, 16));

        byte[] output = [9, 9];
        _images.Setup(s => s.ConvertFormatAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<ConvertFormatOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(output);
        _images.Setup(s => s.RemoveBackgroundAsync(It.IsAny<byte[]>(), It.IsAny<BackgroundRemoveOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(output);
        _tracing.Setup(s => s.TraceColorAsync(It.IsAny<byte[]>(), It.IsAny<TraceColorOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(output);
        _tracing.Setup(s => s.TraceMonochromeAsync(It.IsAny<byte[]>(), It.IsAny<TraceMonochromeOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(output);
    }

    public new void Dispose()
    {
        base.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private void SourceHas(int frames) =>
        _images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "GIF", false, 3, frames));

    private static string Result<TPage>(IRenderedComponent<TPage> cut) where TPage : IComponent
    {
        cut.WaitForStateOrHung(() => cut.FindAll(".download-panel").Count > 0);
        return cut.Find(".download-panel").TextContent;
    }

    [Theory]
    [InlineData(3, "PNG", true)]
    [InlineData(3, "JPG", true)]
    [InlineData(3, "BMP", true)]
    [InlineData(3, "WEBP", false)]
    [InlineData(3, "GIF", false)]
    [InlineData(1, "PNG", false)]
    public void FormatConverter(int frames, string target, bool said)
    {
        SourceHas(frames);
        var cut = Render<FormatConverter>();
        cut.Find("input[type=text]").Change(_source);
        cut.WaitForStateOrHung(() => cut.FindAll(".info-line").Count > 0);
        cut.Find("select").Change(target);
        cut.Find("button.btn-primary").Click();

        var result = Result(cut);
        if (said)
            Assert.Contains(Notice, result);
        else
            Assert.DoesNotContain("Only the first", result);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(1, false)]
    public void MagicWand(int frames, bool said)
    {
        SourceHas(frames);
        var cut = Render<MagicWand>();
        cut.Find("input[type=text]").Change(_source);
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        cut.WaitForStateOrHung(() => cut.FindAll(".error-panel").Count > 0); // no real picture to preview
        cut.Find("button.btn-primary").Click();

        Assert.Equal(said, Result(cut).Contains(Notice));
    }

    [Theory]
    [InlineData("color", 3, true)]
    [InlineData("bw", 3, true)]
    [InlineData("color", 1, false)]
    public void Tracing(string engine, int frames, bool said)
    {
        SourceHas(frames);
        var cut = Render<Tracing>();
        cut.Find($"input[type=radio][value={engine}]").Change(engine);
        cut.Find("input[type=text]").Change(_source);
        cut.Find("button.btn-primary").Click();

        Assert.Equal(said, Result(cut).Contains(Notice));
    }
}
