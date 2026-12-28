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
/// Somebody leaves a page while it still works. The result is saved as asked, but no copy may
/// appear under /temp afterwards: the page that would delete it is gone.
/// </summary>
public class LeavingAPageTests : ClosedPageContext, IDisposable
{
    private static readonly byte[] Output = [9, 9, 9, 9];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-leaving", Guid.NewGuid().ToString("N"));
    private readonly string _pictures;
    private readonly string _temp;
    private readonly Mock<IImageService> _images = new();
    private readonly TaskCompletionSource<byte[]> _work = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LeavingAPageTests()
    {
        _pictures = Directory.CreateDirectory(Path.Combine(_root, "pictures")).FullName;
        _temp = Path.Combine(_root, "temp", "web");

        Services.AddSingleton(_images.Object);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("hasFileSystemAccess", _ => true).SetResult(false);

        _images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 3));
        _images.Setup(s => s.ConvertFormatAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<ConvertFormatOptions>(), It.IsAny<CancellationToken>())).Returns(_work.Task);
        _images.Setup(s => s.ConvertToIcoAsync(It.IsAny<byte[]>(), It.IsAny<int[]>(), It.IsAny<IcoOptions?>(), It.IsAny<CancellationToken>())).Returns(_work.Task);
        _images.Setup(s => s.RasterizeSvgAsync(It.IsAny<byte[]>(), It.IsAny<RasterizeOptions>(), It.IsAny<CancellationToken>())).Returns(_work.Task);
        _images.Setup(s => s.ResizeAsync(It.IsAny<byte[]>(), It.IsAny<ResizeOptions>(), It.IsAny<CancellationToken>())).Returns(_work.Task);
    }

    public new void Dispose()
    {
        base.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private async Task LeaveWhileWorkingAsync<TPage>(string sourceName, string resultName, Action<IRenderedComponent<TPage>>? prepare = null)
        where TPage : IComponent
    {
        var source = Path.Combine(_pictures, sourceName);
        File.WriteAllBytes(source, [1, 2, 3]);
        var cut = Render<TPage>();
        cut.Find("input[type=text]").Change(source);
        prepare?.Invoke(cut);

        var working = cut.Find("button.btn-primary").ClickAsync(new MouseEventArgs());
        Assert.False(working.IsCompleted);
        ((IDisposable)cut.Instance).Dispose();
        _work.SetResult(Output);
        await working.WaitAsync(AsyncSignal.Timeout);

        Assert.Equal(Output, File.ReadAllBytes(Path.Combine(_pictures, resultName))); // it did run to its end
        Assert.Empty(Directory.Exists(_temp) ? Directory.GetFiles(_temp) : []);
    }

    [Fact]
    public Task FormatConverter_LeavesNoCopyBehind() => LeaveWhileWorkingAsync<FormatConverter>("a.jpg", "a.png");

    [Fact]
    public Task IconConverter_LeavesNoCopyBehind() => LeaveWhileWorkingAsync<IconConverter>("a.png", "a.ico");

    [Fact]
    public Task SvgRasterize_LeavesNoCopyBehind() => LeaveWhileWorkingAsync<SvgRasterize>("a.svg", "a.png");

    [Fact]
    public Task ImageResize_LeavesNoCopyBehind() => LeaveWhileWorkingAsync<ImageResize>("a.png", "a-resized.png",
        cut => cut.FindAll("input[type=radio]")[1].Change(ResizeMode.Percentage.ToString()));
}
