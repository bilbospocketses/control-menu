using System.Text;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using SkiaSharp;
using static ControlMenu.Tests.Modules.Imaging.TestImages;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// Files that hold several pictures, an animated GIF or a TIFF with pages, through the real magick.
/// A format that holds one picture gets the first; the others keep them all.
/// </summary>
[Collection(nameof(ImageServiceCollection))]
public class ImageServiceFramesTests
{
    private readonly ImageServiceFixture _fx;

    public ImageServiceFramesTests(ImageServiceFixture fx) => _fx = fx;

    private static byte[] Plain(int w, int h, Color color) => CreatePng(w, h, (_, _) => color);

    private Task<byte[]> RedThenBlueAsync(string format) =>
        _fx.Tools.TwoFramesAsync(format, Plain(40, 40, Color.PureRed), Plain(40, 40, Color.PureBlue));

    private Task<byte[]> RedPageThenSmallBluePageAsync() =>
        _fx.Tools.TwoFramesAsync("TIFF", Plain(40, 40, Color.PureRed), Plain(30, 20, Color.PureBlue));

    /// <summary>As most animations are made: the second frame is only the part that changes.</summary>
    private Task<byte[]> RedThenSmallBluePartAsync(string format) =>
        _fx.Tools.TwoFramesAsync(format, Plain(40, 40, Color.PureRed), Plain(5, 5, Color.PureBlue), "-repage", "40x40+10+10");

    [Fact]
    public async Task GetInfoAsync_AnimatedGif_DescribesTheFirstFrame_AndCountsThem()
    {
        var info = await _fx.Service.GetInfoAsync(await RedThenBlueAsync("GIF"));

        Assert.Equal("GIF", info.Format);
        Assert.Equal((40, 40), (info.Width, info.Height));
        Assert.Equal(2, info.Frames);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public async Task GetInfoAsync_PagesOfDifferentSize_DescribesTheFirst()
    {
        var info = await _fx.Service.GetInfoAsync(await RedPageThenSmallBluePageAsync());

        Assert.Equal("TIFF", info.Format);
        Assert.Equal((40, 40), (info.Width, info.Height));
        Assert.Equal(2, info.Frames);
    }

    [Fact]
    public async Task GetInfoAsync_OnePicture_IsOneFrame()
    {
        Assert.Equal(1, (await _fx.Service.GetInfoAsync(CreatePng(8, 8))).Frames);
    }

    [Theory]
    [InlineData("GIF", "png")]
    [InlineData("GIF", "jpg")]
    [InlineData("GIF", "jpeg")]
    [InlineData("GIF", "bmp")]
    [InlineData("TIFF", "png")]
    [InlineData("TIFF", "jpg")]
    [InlineData("TIFF", "jpeg")]
    [InlineData("TIFF", "bmp")]
    public async Task ConvertFormatAsync_ToAFormatWithOnePicture_TakesTheFirst(string source, string target)
    {
        var output = await _fx.Service.ConvertFormatAsync(await RedThenBlueAsync(source), target);

        Assert.True(ImageService.HoldsOnePicture(target));
        Assert.Equal("40x40", await _fx.IdentifyAsync(output, "%wx%h "));
        var pixel = await _fx.PixelAsync(output, 20, 20);
        Assert.InRange(pixel.Red, 250, 255);
        Assert.InRange(pixel.Blue, 0, 5);
    }

    [Theory]
    [InlineData("GIF", "webp")]
    [InlineData("GIF", "tiff")]
    [InlineData("TIFF", "gif")]
    public async Task ConvertFormatAsync_ToAFormatWithSeveral_KeepsThemAll(string source, string target)
    {
        var output = await _fx.Service.ConvertFormatAsync(await RedThenBlueAsync(source), target);

        Assert.False(ImageService.HoldsOnePicture(target));
        Assert.Equal(2, (await _fx.Service.GetInfoAsync(output)).Frames);
    }

    [Theory]
    [InlineData("GIF", true)]
    [InlineData("GIF", false)]
    [InlineData("TIFF", true)]
    [InlineData("TIFF", false)]
    public async Task RemoveBackgroundAsync_SeveralFrames_WorksOnTheFirst(string source, bool contiguous)
    {
        var first = CreatePng(40, 40, (x, _) => x < 20 ? Color.White : Color.PureRed);
        var both = await _fx.Tools.TwoFramesAsync(source, first, Plain(40, 40, Color.PureBlue));

        var output = await _fx.Service.RemoveBackgroundAsync(both,
            new BackgroundRemoveOptions { SeedX = 2, SeedY = 2, Tolerance = 10, Contiguous = contiguous });

        Assert.Equal("PNG 40x40", await _fx.IdentifyAsync(output, "%m %wx%h "));
        Assert.Equal(0, (await _fx.PixelAsync(output, 5, 5)).Alpha);
        Assert.Equal((255, 0, 0, 255), await _fx.PixelAsync(output, 30, 30));
    }

    /// <summary>
    /// Looks at the finished animation the way a viewer shows it, each frame laid over the one
    /// before: the blue part must have grown with the picture and stayed in its place.
    /// </summary>
    [Theory]
    [InlineData("GIF", ResizeMode.PixelDimensions)]
    [InlineData("GIF", ResizeMode.MaxDimensionFit)]
    [InlineData("GIF", ResizeMode.Percentage)]
    [InlineData("WEBP", ResizeMode.PixelDimensions)]
    [InlineData("WEBP", ResizeMode.MaxDimensionFit)]
    [InlineData("WEBP", ResizeMode.Percentage)]
    public async Task ResizeAsync_AnimationWithPartFrames_KeepsThePartInItsPlace(string format, ResizeMode mode)
    {
        var output = await _fx.Service.ResizeAsync(await RedThenSmallBluePartAsync(format),
            new ResizeOptions { Mode = mode, Width = 80, Height = 80, MaxDimension = 80, Percentage = 200 });

        var shown = Path.Combine(_fx.TempRoot, Guid.NewGuid().ToString("N"));
        await _fx.Tools.MagickAsync(await _fx.Tools.WriteAsync(output), "-coalesce", $"TIFF:{shown}");
        var frames = (await _fx.Tools.MagickAsync("identify", "-format",
            @"%m %wx%h part=%[fx:p{25,25}.b>0.8&&p{25,25}.r<0.2] rest=%[fx:p{5,5}.r>0.8&&p{50,50}.r>0.8]\n", shown))
            .StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(["TIFF 80x80 part=0 rest=1", "TIFF 80x80 part=1 rest=1"], frames);
        Assert.StartsWith(format, await _fx.IdentifyAsync(output, "%m "));
    }

    private const int MovingFrames = 24;

    /// <summary>
    /// 24 frames of 320x180, shown for 5 and 12 hundredths of a second in turn, three times over. A
    /// small ball wanders: over a background that fades, or over nothing, and then each frame is
    /// cleared before the next.
    /// </summary>
    private async Task<byte[]> MovingBallAsync(bool seeThrough)
    {
        var background = await _fx.Tools.WriteAsync(CreatePng(320, 180, (_, y) => new Color(40, (byte)y, 160)));
        var ball = await _fx.Tools.WriteAsync(CreatePng(20, 20, (x, y) =>
            (x - 10) * (x - 10) + (y - 10) * (y - 10) < 81 ? new Color(255, (byte)(y * 12), 0) : new Color(0, 0, 0, 0)));
        var file = Path.Combine(_fx.TempRoot, Guid.NewGuid().ToString("N"));

        var args = new List<string> { "-dispose", seeThrough ? "Background" : "None" };
        for (var i = 0; i < MovingFrames; i++)
        {
            args.AddRange(["-delay", i % 2 == 0 ? "5" : "12"]);
            args.AddRange(i == 0 && !seeThrough ? [background] : ["(", ball, "-repage", $"320x180+{i * 12}+{60 + i}", ")"]);
        }
        await _fx.Tools.MagickAsync([.. args, "-loop", "3", $"GIF:{file}"]);
        return await File.ReadAllBytesAsync(file);
    }

    private Task<byte[]> HalfAsync(byte[] gif) =>
        _fx.Service.ResizeAsync(gif, new ResizeOptions { Mode = ResizeMode.Percentage, Percentage = 50 });

    /// <summary>Half the size with every frame saved whole: right, and large.</summary>
    private async Task<byte[]> HalfInWholeFramesAsync(byte[] gif)
    {
        var file = Path.Combine(_fx.TempRoot, Guid.NewGuid().ToString("N"));
        await _fx.Tools.MagickAsync(await _fx.Tools.WriteAsync(gif), "-coalesce", "-resize", "50%", $"GIF:{file}");
        return await File.ReadAllBytesAsync(file);
    }

    /// <summary>The frames as a viewer shows them, each laid over the ones before.</summary>
    private async Task<List<SKBitmap>> ShownAsync(byte[] gif)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fx.TempRoot, Guid.NewGuid().ToString("N"))).FullName;
        await _fx.Tools.MagickAsync(await _fx.Tools.WriteAsync(gif), "-coalesce", Path.Combine(folder, "%03d.png"));
        return Directory.GetFiles(folder).Order(StringComparer.Ordinal).Select(f => SKBitmap.Decode(f)).ToList();
    }

    [Theory]
    [InlineData(false, 45_000)] // 25 KB, and 74 KB in whole frames
    [InlineData(true, 4_500)]   // 3 KB, and 7 KB in whole frames
    public async Task ResizeAsync_Gif_DoesNotSaveEveryFrameWhole(bool seeThrough, int limit)
    {
        var source = await MovingBallAsync(seeThrough);

        var output = await HalfAsync(source);

        var whole = (await HalfInWholeFramesAsync(source)).Length;
        Assert.True(output.Length < limit && limit < whole, $"{output.Length} bytes, {whole} in whole frames");
    }

    /// <summary>
    /// A GIF has 256 colors, picked anew for each picture in it. So a frame that holds only the part
    /// that changes may differ a little in color from one saved whole, and in nothing else.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResizeAsync_Gif_ShowsWhatWholeFramesShow(bool seeThrough)
    {
        var source = await MovingBallAsync(seeThrough);

        var shown = await ShownAsync(await HalfAsync(source));
        var expected = await ShownAsync(await HalfInWholeFramesAsync(source));

        Assert.Equal(MovingFrames, shown.Count);
        Assert.Equal(MovingFrames, expected.Count);
        Assert.All(shown, frame => Assert.Equal((160, 90), (frame.Width, frame.Height)));
        Assert.All(shown.Zip(expected), frames => Assert.Equal(frames.First.Pixels.Select(p => p.Alpha), frames.Second.Pixels.Select(p => p.Alpha)));
        var largest = shown.Zip(expected).Max(frames => frames.First.Pixels.Zip(frames.Second.Pixels, (a, b) =>
            Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)))).Max());
        Assert.True(largest <= 30, $"The largest difference is {largest} of 255.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResizeAsync_Gif_KeepsItsTimingAndHowOftenItRuns(bool seeThrough)
    {
        var source = await MovingBallAsync(seeThrough);

        var output = await HalfAsync(source);

        Assert.Equal(string.Concat(Enumerable.Repeat("5 12 ", MovingFrames / 2)).Trim(), await _fx.IdentifyAsync(output, "%T "));
        Assert.NotEmpty(LoopOf(source));
        Assert.Equal(LoopOf(source), LoopOf(output));

        // The block that says how often: its name, then five bytes.
        static byte[] LoopOf(byte[] gif)
        {
            var at = gif.AsSpan().IndexOf(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            return at < 0 ? [] : gif.AsSpan(at + 11, 5).ToArray();
        }
    }

    /// <summary>
    /// A GIF without any see-through color, whose first frame does not fill the picture: around it there
    /// is nothing. Each part is cleared before the next, or stays.
    /// </summary>
    [Theory]
    [InlineData(true, ResizeMode.Percentage)]
    [InlineData(true, ResizeMode.PixelDimensions)]
    [InlineData(false, ResizeMode.Percentage)]
    [InlineData(false, ResizeMode.PixelDimensions)]
    public async Task ResizeAsync_GifOfPartsWithNothingBehindThem_StaysSeeThrough(bool cleared, ResizeMode mode)
    {
        const int frames = 8;
        var part = await _fx.Tools.WriteAsync(Plain(20, 20, Color.PureRed));
        var source = Path.Combine(_fx.TempRoot, Guid.NewGuid().ToString("N"));
        await _fx.Tools.MagickAsync([
            "-dispose", cleared ? "Background" : "None", "-delay", "5",
            .. Enumerable.Range(0, frames).SelectMany(i => new[] { "(", part, "-repage", $"160x120+{i * 16}+40", ")" }),
            "-loop", "0", $"GIF:{source}"]);

        var output = await _fx.Service.ResizeAsync(await File.ReadAllBytesAsync(source),
            new ResizeOptions { Mode = mode, Percentage = 50, Width = 80, Height = 60 });

        var shown = await ShownAsync(output);
        Assert.Equal(frames, shown.Count);
        for (var i = 0; i < frames; i++)
        {
            Assert.Equal((80, 60), (shown[i].Width, shown[i].Height));
            // The middle of the part that frame n brought.
            byte Alpha(int n) => shown[i].GetPixel(n * 8 + 5, 25).Alpha;
            Assert.Equal((i, 0, 0), (i, shown[i].GetPixel(79, 59).Alpha, shown[i].GetPixel(0, 0).Alpha));
            Assert.Equal((i, 255), (i, Alpha(i)));
            if (i >= 2) Assert.Equal((i, cleared ? 0 : 255), (i, Alpha(i - 2)));
            if (i < frames - 2) Assert.Equal((i, 0), (i, Alpha(i + 2)));
        }
    }

    [Fact]
    public async Task ResizeAsync_GifWithOneFrame_StaysOne()
    {
        var file = Path.Combine(_fx.TempRoot, Guid.NewGuid().ToString("N"));
        await _fx.Tools.MagickAsync(await _fx.Tools.WriteAsync(Plain(40, 40, Color.PureRed)), $"GIF:{file}");

        var output = await HalfAsync(await File.ReadAllBytesAsync(file));

        Assert.Equal("GIF 20x20", await _fx.IdentifyAsync(output, "%m %wx%h "));
        Assert.Equal((255, 0, 0, 255), await _fx.PixelAsync(output, 10, 10));
    }

    [Fact]
    public async Task ResizeAsync_PagesOfDifferentSize_StaySo()
    {
        var output = await _fx.Service.ResizeAsync(await RedPageThenSmallBluePageAsync(),
            new ResizeOptions { Mode = ResizeMode.Percentage, Percentage = 50 });

        Assert.Equal("20x20 15x10", await _fx.IdentifyAsync(output, "%wx%h "));
    }
}
