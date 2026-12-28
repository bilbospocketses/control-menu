using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Pages;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// What a page says about a picture, and how it names its results, comes from the picture it works
/// on: also when the button is clicked while the page still reads the picture, or when the page has
/// just forgotten what it read.
/// </summary>
public class InfoOfTheRightPictureTests : ClosedPageContext, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-right-picture", Guid.NewGuid().ToString("N"));
    private readonly Queue<HeldAnswer> _held = new();
    private string _format = "GIF";

    /// <summary>An answer of GetInfoAsync that waits until the test lets it go.</summary>
    private sealed class HeldAnswer
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Goes on at once, on the thread that releases it: the page's own.
        public TaskCompletionSource Released { get; } = new();
    }

    public InfoOfTheRightPictureTests()
    {
        Directory.CreateDirectory(_root);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));

        var images = new Mock<IImageService>();
        images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Returns((byte[] picture, CancellationToken _) => AnswerAsync(picture));
        images.Setup(s => s.ConvertFormatAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<ConvertFormatOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync([9, 9]);
        images.Setup(s => s.ResizeAsync(It.IsAny<byte[]>(), It.IsAny<ResizeOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync([9, 9]);
        Services.AddSingleton(images.Object);
    }

    public new void Dispose()
    {
        base.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>The first byte of a picture of this test is the number of its frames.</summary>
    private async Task<ImageInfo> AnswerAsync(byte[] picture)
    {
        if (_held.TryDequeue(out var held))
        {
            held.Asked.SetResult();
            await held.Released.Task;
        }
        return new ImageInfo(16, 16, _format, false, picture.Length, picture[0]);
    }

    private HeldAnswer HoldTheNextAnswer()
    {
        var held = new HeldAnswer();
        _held.Enqueue(held);
        return held;
    }

    private string Picture(string name, byte frames)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [frames]);
        return path;
    }

    private IRenderedComponent<TPage> Open<TPage>(StandInBrowser browser) where TPage : IComponent
    {
        Services.AddSingleton<IJSRuntime>(browser);
        return Render<TPage>();
    }

    private static string Work<TPage>(IRenderedComponent<TPage> cut) where TPage : IComponent
    {
        cut.Find("button.btn-primary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".download-panel, .error-panel").Count > 0);
        Assert.Empty(cut.FindAll(".error-panel").Select(e => e.TextContent.Trim()));
        return cut.Find(".download-panel").TextContent;
    }

    [Fact]
    public async Task FormatConverter_ClickedWhileThePictureIsStillRead_HasTheNotice()
    {
        var cut = Open<FormatConverter>(new StandInBrowser());
        var first = HoldTheNextAnswer();
        cut.Find("input[type=text]").Change(Picture("a.gif", 3));
        await AsyncSignal.ArrivesAsync(first.Asked.Task);

        Assert.Contains("Only the first of 3 frames was used.", Work(cut));
    }

    [Fact]
    public async Task FormatConverter_AfterTwoQuickChanges_HasTheNoticeOfTheSecondPicture()
    {
        var cut = Open<FormatConverter>(new StandInBrowser());
        var (first, second) = (HoldTheNextAnswer(), HoldTheNextAnswer());
        cut.Find("input[type=text]").Change(Picture("a.gif", 3));
        await AsyncSignal.ArrivesAsync(first.Asked.Task);
        cut.Find("input[type=text]").Change(Picture("b.gif", 5));
        await AsyncSignal.ArrivesAsync(second.Asked.Task);

        // The second is there first, and the first comes in on top of it.
        await cut.InvokeAsync(second.Released.SetResult);
        await cut.InvokeAsync(first.Released.SetResult);

        Assert.Contains("Only the first of 5 frames was used.", Work(cut));
    }

    [Fact]
    public void FormatConverter_AfterACanceledDialog_StillHasTheNotice()
    {
        var browser = new StandInBrowser { HasDialogs = true, Picked = ("a.gif", [3]) };
        var cut = Open<FormatConverter>(browser);
        cut.WaitForStateOrHung(() => cut.FindAll("button.btn-secondary").Count > 0);
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".info-line").Count > 0);

        browser.Picked = null;
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".info-line").Count == 0);

        Assert.Contains("Only the first of 3 frames was used.", Work(cut));
    }

    [Theory]
    [InlineData("photo.jpg", "photo-resized.jpg")]
    [InlineData("photo", "photo-resized.jpeg")]
    public async Task ImageResize_ClickedWhileThePictureIsStillRead_NamesBothFilesByWhatItIs(string name, string saved)
    {
        _format = "JPEG";
        var cut = Open<ImageResize>(new StandInBrowser());
        cut.FindAll("input[type=radio]")[1].Change(ResizeMode.Percentage.ToString());
        var first = HoldTheNextAnswer();
        cut.Find("input[type=text]").Change(Picture(name, 1));
        await AsyncSignal.ArrivesAsync(first.Asked.Task);

        Assert.Contains(Path.Combine(_root, saved), Work(cut));
        Assert.EndsWith(".jpg", cut.Find("a.btn-pill-success").GetAttribute("href"));
    }
}
