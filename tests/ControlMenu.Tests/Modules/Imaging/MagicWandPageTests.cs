using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Imaging.Pages;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ControlMenu.Tests.TestHelpers;

// FilePickerResult lives in ControlMenu.Modules.Imaging.Pages (imported above).

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// bUnit render smoke tests for the Magic Wand page. They assert the page renders its shell, that
/// Apply is gated until a seed is set, and — after a source image is loaded via the (mocked) file
/// picker — that the tolerance slider and contiguous checkbox appear. The image service is mocked
/// (GetInfoAsync returns a fixed ImageInfo); these are UI tests, not magick integration tests.
/// </summary>
public class MagicWandPageTests : BunitContext, IDisposable
{
    private readonly Mock<IImageService> _svc = new();
    private readonly string _root;

    public MagicWandPageTests()
    {
        // The page writes a temp web-copy of the source in the data folder when a source loads, so
        // we point that at a real throwaway directory.
        _root = Path.Combine(Path.GetTempPath(), "cm-wand-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        Services.AddSingleton(_svc.Object);
        Services.AddSingleton<IDataPathResolver>(new TestPathResolver(_root));

        // OnAfterRenderAsync probes for the File System Access API. Loose mode lets unconfigured
        // calls (e.g. getElementRect) no-op rather than throw.
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("hasFileSystemAccess", _ => true).SetResult(true);
    }

    /// <summary>A tiny real PNG so the page's decode/info path has valid bytes to work with.</summary>
    private static (string Base64, byte[] Bytes) TinyPng(int w = 16, int h = 16)
    {
        var bytes = TestImages.CreatePng(w, h, (_, _) => TestImages.Color.White);
        return (Convert.ToBase64String(bytes), bytes);
    }

    /// <summary>Waits until the stage shows another picture. An error of the page ends the wait and is named.</summary>
    private static void WaitForNewPicture(IRenderedComponent<MagicWand> cut, string? before)
    {
        cut.WaitForStateOrHung(() => cut.Find("img.wand-image").GetAttribute("src") != before
            || cut.FindAll(".error-panel").Count > 0);
        Assert.Empty(cut.FindAll(".error-panel").Select(e => e.TextContent.Trim()));
    }

    [Fact]
    public void Renders_Heading_And_ApplyButton_NoSource()
    {
        var cut = Render<MagicWand>();

        Assert.Contains("Magic Wand", cut.Find("h1").TextContent);
        // With no source loaded, the Apply button is not rendered yet.
        Assert.Empty(cut.FindAll("button.btn-primary"));
        // The select-image control is present (File System Access mode).
        Assert.Contains("Select Image", cut.Markup);
    }

    [Fact]
    public void AfterSourceLoaded_ShowsToleranceSlider_AndContiguousCheckbox()
    {
        var (b64, _) = TinyPng();
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true)
            .SetResult(new FilePickerResult("logo.png", b64));

        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));

        var cut = Render<MagicWand>();

        // Drive the file picker → loads source → controls appear.
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("input.tolerance-slider").Count > 0);

        Assert.Single(cut.FindAll("input.tolerance-slider"));
        Assert.Single(cut.FindAll("input[type=checkbox]")); // the Contiguous checkbox
    }

    /// <summary>"Seed" is a word of the code. The page speaks of the spot that was clicked.</summary>
    [Fact]
    public void ThePage_SpeaksOfTheSpotThatWasClicked_AndNotOfASeed()
    {
        var (b64, _) = TinyPng();
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true)
            .SetResult(new FilePickerResult("logo.png", b64));
        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true)
            .SetResult(new ElementRect(16, 16, 16, 16));
        var cut = Render<MagicWand>();
        string Text() => PageText.Of(cut);

        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);

        Assert.Contains("How close a color must be to the spot you clicked to be removed. A higher number removes more.", Text());
        Assert.Contains("Contiguous (only the region connected to the spot you clicked)", Text());
        Assert.Contains("remove every matching color anywhere in the image", Text());
        Assert.Contains("no spot clicked yet", Text());
        Assert.DoesNotContain("seed", Text(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("colour", Text()); // spelling: allow (what must not come back)

        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        cut.WaitForStateOrHung(() => cut.FindAll(".seed-marker").Count > 0);

        Assert.Contains("you clicked (5, 5)", Text());
        Assert.DoesNotContain("seed", Text(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_IsDisabled_UntilSeedSet()
    {
        var (b64, _) = TinyPng();
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true)
            .SetResult(new FilePickerResult("logo.png", b64));

        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));

        var cut = Render<MagicWand>();
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("button.btn-primary").Count > 0);

        // No seed yet → Apply disabled.
        var apply = cut.Find("button.btn-primary");
        Assert.True(apply.HasAttribute("disabled"));
    }

    [Fact]
    public void LivePreview_ServedViaTempUrl_NotBase64DataUrlOverCircuit()
    {
        var (b64, _) = TinyPng();
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true)
            .SetResult(new FilePickerResult("logo.png", b64));
        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));
        // Click-to-seed reads the element rect; a 1:1 natural/rendered mapping keeps the math simple.
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true)
            .SetResult(new ElementRect(16, 16, 16, 16));

        var cut = Render<MagicWand>();
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);

        var sourceSrc = cut.Find("img.wand-image").GetAttribute("src");
        // Click a pixel → seeds → fires the live flood-fill preview.
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        WaitForNewPicture(cut, sourceSrc);

        var previewSrc = cut.Find("img.wand-image").GetAttribute("src")!;
        // The preview must be served off the circuit via a /temp web-copy, not a full base64 data: URL.
        Assert.StartsWith("/temp/", previewSrc);
        Assert.DoesNotContain("data:", previewSrc);
    }

    [Fact]
    public void Apply_PreviewAndDownload_ServedViaTempUrl_NotBase64DataUrlOverCircuit()
    {
        var (b64, _) = TinyPng();
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true)
            .SetResult(new FilePickerResult("logo.png", b64));
        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true)
            .SetResult(new ElementRect(16, 16, 16, 16));
        // Apply: magick returns a PNG; the native save returns a path so the result panel renders.
        var (_, outBytes) = TinyPng(8, 8);
        _svc.Setup(s => s.RemoveBackgroundAsync(It.IsAny<byte[]>(), It.IsAny<BackgroundRemoveOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(outBytes);
        JSInterop.Setup<string?>("filePickerSaveAs", _ => true).SetResult("C:\\out\\logo-nobg.png");

        var cut = Render<MagicWand>();
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        cut.WaitForStateOrHung(() => !cut.Find("button.btn-primary").HasAttribute("disabled"));

        cut.Find("button.btn-primary").Click(); // Apply & Save
        cut.WaitForStateOrHung(() => cut.FindAll("a.btn-pill-success").Count > 0);

        var previewSrc = cut.Find("img.wand-image").GetAttribute("src")!;
        var downloadHref = cut.Find("a.btn-pill-success").GetAttribute("href")!;
        // Both the authoritative result preview and the download link come off the circuit via /temp.
        Assert.StartsWith("/temp/", previewSrc);
        Assert.DoesNotContain("data:", previewSrc);
        Assert.StartsWith("/temp/", downloadHref);
    }

    [Fact]
    public void Previews_DoNotAccumulate_AndDisposeClearsTempFiles()
    {
        var (b64, _) = TinyPng();
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true)
            .SetResult(new FilePickerResult("logo.png", b64));
        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImageInfo(16, 16, "PNG", false, 256));
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true)
            .SetResult(new ElementRect(16, 16, 16, 16));

        var cut = Render<MagicWand>();
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);

        var tempDir = Path.Combine(_root, "temp", "web");

        // First seed → first live preview.
        var src0 = cut.Find("img.wand-image").GetAttribute("src");
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 5, OffsetY = 5 });
        WaitForNewPicture(cut, src0);

        // Second seed → second preview. The prior preview copy must be replaced, not accumulated.
        var src1 = cut.Find("img.wand-image").GetAttribute("src");
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 6, OffsetY = 6 });
        WaitForNewPicture(cut, src1);

        // Exactly the source web-copy + one preview copy remain (would be 3 if previews accumulated).
        cut.WaitForAssertionOrHung(
            () => Assert.Equal(2, Directory.GetFiles(tempDir, "*.png").Length));

        // Disposing the component (what the framework does on navigate-away) deletes its
        // tracked /temp copies. Dispose is idempotent, so the context's later teardown is a no-op.
        ((IDisposable)cut.Instance).Dispose();
        Assert.Empty(Directory.GetFiles(tempDir, "*.png"));
    }

    // Without a mouse: the spot is entered as two numbers beside the picture.

    /// <summary>The page with a picture of 16 x 8 pixels, and what the last Apply was asked for.</summary>
    private (IRenderedComponent<MagicWand> Page, List<BackgroundRemoveOptions> Applied) WithAPicture()
    {
        var bytes = TestImages.CreatePng(16, 8, (_, _) => TestImages.Color.White);
        JSInterop.Setup<FilePickerResult?>("filePickerOpen", _ => true).SetResult(new FilePickerResult("logo.png", Convert.ToBase64String(bytes)));
        JSInterop.Setup<ElementRect?>("getElementRect", _ => true).SetResult(new ElementRect(16, 8, 16, 8));
        JSInterop.Setup<string?>("filePickerSaveAs", _ => true).SetResult("logo-nobg.png");
        _svc.Setup(s => s.GetInfoAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ImageInfo(16, 8, "PNG", false, 256));
        var applied = new List<BackgroundRemoveOptions>();
        _svc.Setup(s => s.RemoveBackgroundAsync(It.IsAny<byte[]>(), It.IsAny<BackgroundRemoveOptions>(), It.IsAny<CancellationToken>()))
            .Callback((byte[] _, BackgroundRemoveOptions options, CancellationToken _) => applied.Add(options)).ReturnsAsync(bytes);
        var cut = Render<MagicWand>();
        cut.Find("button.btn-secondary").Click();
        cut.WaitForStateOrHung(() => cut.FindAll("img.wand-image").Count > 0);
        return (cut, applied);
    }

    private static AngleSharp.Dom.IElement? Field(IRenderedComponent<MagicWand> cut, string axis) =>
        cut.FindAll("label").FirstOrDefault(l => l.TextContent.Trim() == $"{axis} (pixels)")?.GetAttribute("for") is { } id ? cut.Find($"#{id}") : null;

    private static void Enter(IRenderedComponent<MagicWand> cut, string axis, string value)
    {
        Assert.NotNull(Field(cut, axis));
        Field(cut, axis)!.Change(value);
    }

    private static (string?, string?) Entered(IRenderedComponent<MagicWand> cut) => (Field(cut, "X")?.GetAttribute("value"), Field(cut, "Y")?.GetAttribute("value"));

    private static bool CanApply(IRenderedComponent<MagicWand> cut) => !cut.Find("button.btn-primary").HasAttribute("disabled");

    [Fact]
    public void ASpotThatIsEntered_DoesWhatAClickDoes()
    {
        var (cut, applied) = WithAPicture();
        var source = cut.Find("img.wand-image").GetAttribute("src");

        Enter(cut, "X", "5");
        Assert.False(CanApply(cut)); // one number is no spot
        Assert.Empty(cut.FindAll(".seed-marker"));
        Enter(cut, "Y", "6");
        WaitForNewPicture(cut, source);

        Assert.Contains("you clicked (5, 6)", PageText.Of(cut));
        Assert.Equal("left:31.25%; top:75%;", cut.Find(".seed-marker").GetAttribute("style"));
        Assert.True(CanApply(cut));
        cut.Find("button.btn-primary").Click();
        cut.WaitForStateOrHung(() => applied.Count > 0);
        Assert.Equal((5, 6), (applied[0].SeedX, applied[0].SeedY));
    }

    [Theory]
    [InlineData("999", "-3", "15", "0")]
    [InlineData("-1", "8", "0", "7")]
    [InlineData("15", "7", "15", "7")]
    public void ASpotThatIsEntered_StaysInsideThePicture(string x, string y, string heldX, string heldY)
    {
        var (cut, _) = WithAPicture();

        Enter(cut, "X", x);
        Enter(cut, "Y", y);

        Assert.Equal((heldX, heldY), Entered(cut));
        Assert.Equal(("0", "15", "0", "7"), (Field(cut, "X")!.GetAttribute("min"), Field(cut, "X")!.GetAttribute("max"), Field(cut, "Y")!.GetAttribute("min"), Field(cut, "Y")!.GetAttribute("max")));
    }

    [Fact]
    public void AClick_FillsTheFields_AndAnEmptiedFieldTakesTheSpotAway()
    {
        var (cut, _) = WithAPicture();
        var source = cut.Find("img.wand-image").GetAttribute("src");
        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 3, OffsetY = 2 });
        WaitForNewPicture(cut, source);
        Assert.Equal(("3", "2"), Entered(cut));

        Enter(cut, "X", "");

        Assert.False(CanApply(cut));
        Assert.Empty(cut.FindAll(".seed-marker"));
        Assert.Equal(source, cut.Find("img.wand-image").GetAttribute("src"));
        Assert.Contains("Click a pixel in the image above, or enter its X and Y, to enable Apply.", PageText.Of(cut));
    }

    [Fact]
    public void ThePicture_HasATextInItsPlace()
    {
        var (cut, _) = WithAPicture();
        var source = cut.Find("img.wand-image").GetAttribute("src");
        Assert.Equal("The image you selected", cut.Find("img.wand-image").GetAttribute("alt"));

        cut.Find("img.wand-image").Click(new MouseEventArgs { OffsetX = 3, OffsetY = 2 });
        WaitForNewPicture(cut, source);

        Assert.Equal("The image without the background", cut.Find("img.wand-image").GetAttribute("alt"));
    }

    public new void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
        base.Dispose();
    }
}
