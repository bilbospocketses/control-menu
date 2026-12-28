using ControlMenu.Modules.Imaging.Services;

namespace ControlMenu.Tests.Modules.Imaging;

[Collection(nameof(ImageServiceCollection))]
public class ImageServiceGetInfoTests
{
    private readonly ImageServiceFixture _fx;

    public ImageServiceGetInfoTests(ImageServiceFixture fx) => _fx = fx;

    [Fact]
    public async Task GetInfoAsync_ReturnsWidthHeightFormat_ForPng()
    {
        var png = TestImages.CreatePng(256, 128);

        ImageInfo info = await _fx.Service.GetInfoAsync(png);

        Assert.Equal(256, info.Width);
        Assert.Equal(128, info.Height);
        Assert.Equal("PNG", info.Format);
        Assert.True(info.HasAlpha);
    }

    /// <summary>
    /// The app's own policy.xml is the one in force here, on every system: it refuses the plain
    /// PBM format, which magick reads without it.
    /// </summary>
    [Fact]
    public async Task GetInfoAsync_RefusesAFormatTheAppsPolicyDoesNotList()
    {
        var error = await Assert.ThrowsAsync<ImagingException>(
            () => _fx.Service.GetInfoAsync("P1\n1 1\n0\n"u8.ToArray()));

        Assert.Contains("security policy", error.Message);
    }
}
