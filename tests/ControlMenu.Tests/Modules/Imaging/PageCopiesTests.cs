using AngleSharp.Dom;
using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Pages;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// The copies five imaging pages make for their preview and for "Download Copy", in an installed
/// app: nothing can be written to the program folder, and the copies lie in the data folder. If one
/// cannot be written there either, the person's file is saved all the same, and the page says so.
/// </summary>
public class PageCopiesTests : ClosedPageContext, IDisposable
{
    private static readonly byte[] Source = TestImages.CreatePng(16, 16, (_, _) => TestImages.Color.White);
    private static readonly byte[] Output = TestImages.CreatePng(8, 8);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-page-copies", Guid.NewGuid().ToString("N"));
    private readonly string _pictures;
    private readonly string _webRoot;
    private readonly string _copies;

    public PageCopiesTests()
    {
        _pictures = Directory.CreateDirectory(Path.Combine(_root, "pictures")).FullName;
        _webRoot = Directory.CreateDirectory(Path.Combine(_root, "program", "current", "wwwroot")).FullName;
        _copies = Path.Combine(_root, "data", "temp", "web");
        CannotBeMade(Path.Combine(_webRoot, "temp"));

        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.WebRootPath).Returns(_webRoot);
        Services.AddSingleton(env.Object);
        Services.AddSingleton<IDataPathResolver>(new InstalledPathResolver(Path.Combine(_root, "program"), Path.Combine(_root, "data")));

        var images = new Mock<IImageService>();
        images.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 3));
        images.Setup(s => s.ConvertFormatAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<ConvertFormatOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(Output);
        images.Setup(s => s.ConvertToIcoAsync(It.IsAny<byte[]>(), It.IsAny<int[]>(), It.IsAny<IcoOptions?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Output);
        images.Setup(s => s.RasterizeSvgAsync(It.IsAny<byte[]>(), It.IsAny<RasterizeOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(Output);
        images.Setup(s => s.ResizeAsync(It.IsAny<byte[]>(), It.IsAny<ResizeOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(Output);
        images.Setup(s => s.RemoveBackgroundAsync(It.IsAny<byte[]>(), It.IsAny<BackgroundRemoveOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(Output);
        Services.AddSingleton(images.Object);
    }

    public new void Dispose()
    {
        base.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A file in its place keeps a folder from being made, on every system.</summary>
    private static void CannotBeMade(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.WriteAllText(folder, "");
    }

    private static void AssertNoError<TPage>(IRenderedComponent<TPage> cut) where TPage : IComponent =>
        Assert.Empty(cut.FindAll(".error-panel").Select(e => e.TextContent.Trim()));

    /// <summary>The copy behind an address of the page.</summary>
    private byte[] CopyAt(string? address)
    {
        Assert.StartsWith("/temp/", address);
        return File.ReadAllBytes(Path.Combine(_copies, address!["/temp/".Length..]));
    }

    private IRenderedComponent<TPage> Open<TPage>(string source, StandInBrowser browser) where TPage : IComponent
    {
        Services.AddSingleton<IJSRuntime>(browser);
        var cut = Render<TPage>();
        if (browser.HasDialogs)
        {
            browser.Picked = (source, Source);
            cut.WaitForStateOrHung(() => cut.FindAll("button.btn-secondary").Count > 0);
            cut.Find("button.btn-secondary").Click();
            cut.WaitForStateOrHung(() => cut.FindAll(".file-info").Count > 0);
        }
        else
        {
            var path = Path.Combine(_pictures, source);
            File.WriteAllBytes(path, Source);
            cut.Find("input[type=text]").Change(path);
        }
        return cut;
    }

    private static void ByPercentage(IRenderedComponent<ImageResize> cut) =>
        cut.FindAll("input[type=radio]")[1].Change(ResizeMode.Percentage.ToString());

    private static void WaitForThePicture(IRenderedComponent<MagicWand> cut)
    {
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image, .error-panel").Count > 0);
        AssertNoError(cut);
    }

    /// <summary>Shows the picture, picks a pixel and shows the preview.</summary>
    private void PickAPixel(IRenderedComponent<MagicWand> cut)
    {
        WaitForThePicture(cut);
        var picture = cut.Find("img.wand-image").GetAttribute("src");
        Assert.Equal(Source, CopyAt(picture));

        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        cut.WaitForStateOrHung(() => cut.Find("img.wand-image").GetAttribute("src") != picture || cut.FindAll(".error-panel").Count > 0);
        AssertNoError(cut);
        Assert.NotEmpty(CopyAt(cut.Find("img.wand-image").GetAttribute("src")));
    }

    /// <summary>Lets a page do its work once, and again, and looks at it after each.</summary>
    private void Work<TPage>(string source, string result, bool dialogs, Action<IRenderedComponent<TPage>> prepare,
        Action before, Action<Func<string, IReadOnlyList<IElement>>> after, Action<Func<string, IReadOnlyList<IElement>>> afterTheSecond)
        where TPage : IComponent
    {
        var browser = new StandInBrowser { HasDialogs = dialogs };
        var cut = Open<TPage>(source, browser);
        prepare(cut);
        before();

        cut.Find("button.btn-primary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".download-panel, .error-panel").Count > 0);

        AssertNoError(cut);
        Assert.Equal(Output, dialogs ? browser.Saved : File.ReadAllBytes(Path.Combine(_pictures, result)));
        after(cut.FindAll);

        if (File.Exists(_copies))
            File.Delete(_copies);
        var link = cut.FindAll("a.btn-pill-success").FirstOrDefault()?.GetAttribute("href");
        cut.Find("button.btn-primary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".error-panel").Count > 0
            || cut.FindAll("a.btn-pill-success").FirstOrDefault()?.GetAttribute("href") is { } next && next != link);
        AssertNoError(cut);
        afterTheSecond(cut.FindAll);
    }

    private void WorkOn(string page, bool dialogs, Action before, Action<Func<string, IReadOnlyList<IElement>>> after,
        Action<Func<string, IReadOnlyList<IElement>>> afterTheSecond)
    {
        switch (page)
        {
            case nameof(FormatConverter): Work<FormatConverter>("a.jpg", "a.png", dialogs, _ => { }, before, after, afterTheSecond); break;
            case nameof(IconConverter): Work<IconConverter>("a.png", "a.ico", dialogs, _ => { }, before, after, afterTheSecond); break;
            case nameof(ImageResize): Work<ImageResize>("a.png", "a-resized.png", dialogs, ByPercentage, before, after, afterTheSecond); break;
            case nameof(SvgRasterize): Work<SvgRasterize>("a.svg", "a.png", dialogs, _ => { }, before, after, afterTheSecond); break;
            case nameof(MagicWand): Work<MagicWand>("a.png", "a-nobg.png", dialogs, PickAPixel, before, after, afterTheSecond); break;
            default: throw new ArgumentOutOfRangeException(nameof(page), page, null);
        }
    }

    public static TheoryData<string, bool> PagesAndBrowsers()
    {
        var all = new TheoryData<string, bool>();
        foreach (var page in new[] { nameof(FormatConverter), nameof(IconConverter), nameof(ImageResize), nameof(SvgRasterize), nameof(MagicWand) })
        {
            all.Add(page, false);
            all.Add(page, true);
        }
        return all;
    }

    [Theory]
    [MemberData(nameof(PagesAndBrowsers))]
    public void WithoutWritingToTheProgramFolder_ThePreviewAndTheDownloadAreThere(string page, bool dialogs)
    {
        WorkOn(page, dialogs, before: () => { }, after: IsThere, afterTheSecond: IsThere);

        void IsThere(Func<string, IReadOnlyList<IElement>> find)
        {
            var link = Assert.Single(find("a.btn-pill-success")).GetAttribute("href");
            Assert.Equal(Output, CopyAt(link));
            Assert.All(find("img.wand-image"), picture => Assert.Equal(link, picture.GetAttribute("src")));
            Assert.Empty(Directory.GetDirectories(_webRoot));
        }
    }

    [Theory]
    [MemberData(nameof(PagesAndBrowsers))]
    public void WhenOnlyTheCopyFails_ThePageSaysThatTheFileIsSaved(string page, bool dialogs)
    {
        WorkOn(page, dialogs, before: () => CannotBeMade(_copies),
            after: find =>
            {
                Assert.Empty(find("a.btn-pill-success"));
                var said = Assert.Single(find(".download-panel")).TextContent;
                Assert.Contains("successfully", said);
                Assert.Contains("The file is saved.", said);
                Assert.Contains("the preview", said);
            },
            afterTheSecond: find => Assert.DoesNotContain("The file is saved.", Assert.Single(find(".download-panel")).TextContent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MagicWand_SaysThatThePictureIsMissing(bool dialogs)
    {
        CannotBeMade(_copies);

        var cut = Open<MagicWand>("a.png", new StandInBrowser { HasDialogs = dialogs });
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image, .error-panel").Count > 0);

        Assert.Contains("the picture is missing here", cut.Find(".error-panel").TextContent);
        Assert.Empty(cut.FindAll("img.wand-image"));
        Assert.DoesNotContain("in the image above", cut.Markup);
    }

    [Fact]
    public void MagicWand_SaysThatThePreviewIsMissing_AndStillSaves()
    {
        var cut = Open<MagicWand>("a.png", new StandInBrowser());
        WaitForThePicture(cut);
        CannotBeMade(_copies);

        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        cut.WaitForStateOrHung(() => cut.FindAll(".error-panel").Count > 0);
        Assert.Contains("The preview is missing", cut.Find(".error-panel").TextContent);

        cut.Find("button.btn-primary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll(".download-panel").Count > 0);
        AssertNoError(cut);
        Assert.Equal(Output, File.ReadAllBytes(Path.Combine(_pictures, "a-nobg.png")));
    }
}
