using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// Integration tests for <see cref="ImageService.ConvertFormatAsync"/>. These drive the
/// real magick (via <see cref="ImageServiceFixture"/>): a PNG is encoded into
/// the target container and we re-identify the bytes with <see cref="ImageService.GetInfoAsync"/>
/// to assert the output really is the requested format (magick reports the format code via %m).
///
/// Which encoders a build of magick has is decided when it is built; policy.xml restricts them
/// further. Every format asserted here is one the page offers.
/// </summary>
[Collection(nameof(ImageServiceCollection))]
public class ImageServiceConvertFormatTests
{
    private readonly ImageServiceFixture _fx;

    public ImageServiceConvertFormatTests(ImageServiceFixture fx) => _fx = fx;

    [Fact]
    public async Task ConvertFormatAsync_PngToJpg_ProducesJpeg()
    {
        var png = TestImages.CreatePng(256, 128);

        byte[] outBytes = await _fx.Service.ConvertFormatAsync(png, "jpg");

        Assert.NotEmpty(outBytes);
        ImageInfo info = await _fx.Service.GetInfoAsync(outBytes);
        // magick's %m reports "JPEG" for the JPEG container regardless of .jpg/.jpeg extension.
        Assert.Equal("JPEG", info.Format);
        Assert.Equal(256, info.Width);
        Assert.Equal(128, info.Height);
    }

    [Fact]
    public async Task ConvertFormatAsync_PngToWebp_ProducesWebp()
    {
        var png = TestImages.CreatePng(200, 100);

        byte[] outBytes = await _fx.Service.ConvertFormatAsync(png, "webp");

        Assert.NotEmpty(outBytes);
        ImageInfo info = await _fx.Service.GetInfoAsync(outBytes);
        Assert.Equal("WEBP", info.Format);
        Assert.Equal(200, info.Width);
        Assert.Equal(100, info.Height);
    }

    [Fact]
    public async Task ConvertFormatAsync_PngToTiff_ProducesTiff()
    {
        var png = TestImages.CreatePng(64, 64);

        byte[] outBytes = await _fx.Service.ConvertFormatAsync(png, "tiff");

        Assert.NotEmpty(outBytes);
        ImageInfo info = await _fx.Service.GetInfoAsync(outBytes);
        Assert.Equal("TIFF", info.Format);
    }

    [Fact]
    public async Task ConvertFormatAsync_NormalizesTargetFormat_LeadingDotAndCase()
    {
        var png = TestImages.CreatePng(48, 48);

        // ".JPG" with a leading dot, upper-case, surrounding whitespace must normalize to jpg.
        byte[] outBytes = await _fx.Service.ConvertFormatAsync(png, "  .JPG  ");

        ImageInfo info = await _fx.Service.GetInfoAsync(outBytes);
        Assert.Equal("JPEG", info.Format);
    }

    [Fact]
    public async Task ConvertFormatAsync_RespectsQualityOption_SmallerAtLowQuality()
    {
        // A larger image so the quantizer has room to make a size difference.
        var png = TestImages.CreatePng(512, 512);

        byte[] high = await _fx.Service.ConvertFormatAsync(png, "jpg", new ConvertFormatOptions { Quality = 95 });
        byte[] low = await _fx.Service.ConvertFormatAsync(png, "jpg", new ConvertFormatOptions { Quality = 10 });

        // Both must be real JPEGs...
        Assert.Equal("JPEG", (await _fx.Service.GetInfoAsync(high)).Format);
        Assert.Equal("JPEG", (await _fx.Service.GetInfoAsync(low)).Format);
        // ...and -quality must actually be wired through: q10 < q95.
        Assert.True(low.Length < high.Length,
            $"Expected low-quality JPEG ({low.Length} B) to be smaller than high-quality ({high.Length} B)");
    }

    [Theory]
    // A crafted target format that tries to smuggle a magick operator through the out.<ext> path
    // (e.g. -write/-read or another coder) must be rejected by the allowlist BEFORE magick runs.
    [InlineData("png\" -write evil")]   // quote-break + extra operator
    [InlineData("png -write evil.gif")] // space-separated extra tokens
    [InlineData("exr")]                 // a real magick coder, but not on our output allowlist
    [InlineData("svg")]                 // deliberately excluded (SVG never leaves magick as output)
    [InlineData("xc")]                  // pseudo-coder
    public async Task ConvertFormatAsync_RejectsDisallowedTargetFormat(string badFormat)
    {
        // The allowlist gate runs in-memory before any process spawn or file write, so this does
        // NOT need magick installed -- it asserts the injection-closing validation directly.
        var png = TestImages.CreatePng(32, 32);

        await Assert.ThrowsAsync<ArgumentException>(
            () => _fx.Service.ConvertFormatAsync(png, badFormat));
    }

    /// <summary>
    /// The page offers AVIF, so the program has to write it: a real AVIF, not another format under
    /// that name. On Windows this asks the version Control Menu ships.
    /// </summary>
    [Fact]
    public async Task ConvertFormatAsync_PngToAvif_ProducesAvif()
    {
        byte[] outBytes = await _fx.Service.ConvertFormatAsync(TestImages.CreatePng(96, 96), "avif");

        // An AVIF names itself in its first box: "ftyp", then the brand.
        Assert.Equal("ftypavif", System.Text.Encoding.ASCII.GetString(outBytes, 4, 8));
        ImageInfo info = await _fx.Service.GetInfoAsync(outBytes);
        Assert.Equal(96, info.Width);
        Assert.Equal(96, info.Height);
    }
}
