using System.Text;
using ControlMenu.Modules.Imaging.Services;
using ControlMenu.Modules.Imaging.Services.Options;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// Integration tests for <see cref="TracingService"/>. These drive the real programs end-to-end
/// (via <see cref="TracingServiceFixture"/>):
///   * <see cref="TracingService.TraceColorAsync"/> -> magick, then vtracer.
///   * <see cref="TracingService.TraceMonochromeAsync"/> -> magick (PNG->bilevel BMP), then potrace.
/// A missing program fails the tests that need it, and only those.
///
/// We assert on the ACTUAL SVG output: the bytes must decode to text that opens like an SVG
/// document (XML prolog / &lt;svg&gt; root) and carries real geometry (&lt;path&gt; ... &lt;/svg&gt;).
/// </summary>
[Collection(nameof(TracingServiceCollection))]
public class TracingServiceTests
{
    private readonly TracingServiceFixture _fx;

    public TracingServiceTests(TracingServiceFixture fx) => _fx = fx;

    /// <summary>A multi-color PNG (white bg, red square, blue circle, black bar) so the color
    /// tracer has several regions to vectorize.</summary>
    private static byte[] CreateMultiColorPng(int w, int h) => TestImages.CreatePng(w, h, (x, y) =>
        InRectangle(x, y, w * 0.12, h * 0.70, w * 0.30, h * 0.12) ? TestImages.Color.Black
        : InCircle(x, y, w * 0.70, h * 0.65, Math.Min(w, h) * 0.20) ? TestImages.Color.PureBlue
        : InRectangle(x, y, w * 0.10, h * 0.10, w * 0.35, h * 0.35) ? TestImages.Color.PureRed
        : TestImages.Color.White);

    /// <summary>A black-on-white PNG (white bg with solid black shapes) for the monochrome tracer.</summary>
    private static byte[] CreateBlackOnWhitePng(int w, int h) => TestImages.CreatePng(w, h, (x, y) =>
        InRectangle(x, y, w * 0.15, h * 0.15, w * 0.40, h * 0.40)
        || InCircle(x, y, w * 0.65, h * 0.65, Math.Min(w, h) * 0.22)
            ? TestImages.Color.Black
            : TestImages.Color.White);

    // By the middle of the pixel.
    private static bool InRectangle(int x, int y, double left, double top, double width, double height) =>
        x + 0.5 >= left && x + 0.5 < left + width && y + 0.5 >= top && y + 0.5 < top + height;

    private static bool InCircle(int x, int y, double centerX, double centerY, double radius) =>
        Math.Pow(x + 0.5 - centerX, 2) + Math.Pow(y + 0.5 - centerY, 2) <= radius * radius;

    private static string AsText(byte[] svg) => Encoding.UTF8.GetString(svg);

    private static void AssertLooksLikeSvg(byte[] output)
    {
        Assert.NotNull(output);
        Assert.NotEmpty(output);

        var text = AsText(output).TrimStart('﻿').TrimStart();
        // Opens like an SVG document: either an XML prolog or straight into the <svg> root.
        Assert.True(
            text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("<!DOCTYPE svg", StringComparison.OrdinalIgnoreCase),
            $"Output does not open like an SVG document. First 80 chars: '{text[..Math.Min(80, text.Length)]}'");

        // Carries real geometry and closes the root element.
        Assert.Contains("<svg", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<path", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("</svg>", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TraceColorAsync_ProducesSvg()
    {
        var png = CreateMultiColorPng(96, 96);
        var options = new TraceColorOptions(); // defaults: colormode color, spline, etc.

        byte[] svg = await _fx.Service.TraceColorAsync(png, options);

        AssertLooksLikeSvg(svg);
        // vtracer stamps its generator comment — confirms the COLOR path (vtracer), not potrace.
        Assert.Contains("VTracer", AsText(svg), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TraceMonochromeAsync_ProducesSvg()
    {
        var png = CreateBlackOnWhitePng(96, 96);
        var options = new TraceMonochromeOptions { Threshold = 0.5 };

        byte[] svg = await _fx.Service.TraceMonochromeAsync(png, options);

        AssertLooksLikeSvg(svg);
    }

    [Fact]
    public async Task TraceColorAsync_EmptyInput_Throws()
    {
        // Empty input is rejected by argument validation BEFORE any process spawns.
        await Assert.ThrowsAsync<ArgumentException>(
            () => _fx.Service.TraceColorAsync([], new TraceColorOptions()));
    }

    [Fact]
    public async Task TraceMonochromeAsync_NonImageInput_ThrowsImagingException()
    {
        // Non-empty but not a decodable image: magick's BMP-conversion step must fail and surface
        // as our typed ImagingException, not an unhandled crash.
        var garbage = new byte[] { 0x00, 0x01, 0x02, 0xFF, 0xFE, 0x10, 0x20, 0x42, 0x4D, 0x00 };

        await Assert.ThrowsAsync<ImagingException>(
            () => _fx.Service.TraceMonochromeAsync(garbage, new TraceMonochromeOptions()));
    }

    private async Task<byte[]> BlackShapesThenWhiteAsync(string format) => await _fx.Tools.TwoFramesAsync(format,
        CreateBlackOnWhitePng(96, 96), TestImages.CreatePng(96, 96, (_, _) => TestImages.Color.White));

    [Theory]
    [InlineData("GIF")]
    [InlineData("TIFF")]
    public async Task TraceMonochromeAsync_SeveralFrames_TracesTheFirst(string format)
    {
        byte[] svg = await _fx.Service.TraceMonochromeAsync(await BlackShapesThenWhiteAsync(format), new TraceMonochromeOptions());

        AssertLooksLikeSvg(svg); // the second frame is empty and would have no path
    }

    /// <summary>The way up to vtracer, with a stand-in for vtracer itself: it gets one PNG, the first frame.</summary>
    [Theory]
    [InlineData("GIF")]
    [InlineData("TIFF")]
    public async Task TraceColorAsync_SeveralFrames_GivesVtracerTheFirst(string format)
    {
        var tracer = new StandInVtracer(_fx.Tools);
        var service = new TracingService(tracer, tracer, new TestPathResolver(_fx.TempRoot));

        await service.TraceColorAsync(await BlackShapesThenWhiteAsync(format), new TraceColorOptions());

        Assert.NotNull(tracer.Input);
        var seen = (await _fx.Tools.MagickAsync("identify", "-format", @"%m %wx%h %[fx:round(p{30,30}.r)]\n",
            await _fx.Tools.WriteAsync(tracer.Input))).StandardOutput.Trim();
        Assert.Equal("PNG 96x96 0", seen); // black at 30,30: the first frame
    }

    /// <summary>vtracer 1.0 renamed four options and refuses the old names. Either one can be installed: the update is offered in Settings.</summary>
    [Theory]
    [InlineData("    --colormode <color_mode>\n -p, --color_precision <color_precision>\n -f, --filter_speckle <filter_speckle>\n    --path_precision <path_precision>",
        "color", "--colormode color --hierarchical cutout --mode polygon --filter_speckle 5 --color_precision 7 --path_precision 3")]
    [InlineData("    --clustering <CLUSTERING>\n -f, --filter-speckle <FILTER_SPECKLE>\n -p, --color-precision <COLOR_PRECISION>\n    --path-precision <PATH_PRECISION>",
        "color", "--clustering color-cluster --hierarchical cutout --mode polygon --filter-speckle 5 --color-precision 7 --path-precision 3")]
    [InlineData("    --clustering <CLUSTERING>\n -f, --filter-speckle <FILTER_SPECKLE>\n -p, --color-precision <COLOR_PRECISION>\n    --path-precision <PATH_PRECISION>",
        "bw", "--clustering bw --hierarchical cutout --mode polygon --filter-speckle 5 --color-precision 7 --path-precision 3")]
    public async Task TraceColorAsync_UsesTheNamesThatTheInstalledVtracerKnows(string help, string colorMode, string expected)
    {
        var tracer = new StandInVtracer(_fx.Tools, help);
        var service = new TracingService(tracer, tracer, new TestPathResolver(_fx.TempRoot));

        await service.TraceColorAsync(CreateMultiColorPng(16, 16),
            new TraceColorOptions { ColorMode = colorMode, Hierarchical = "cutout", Mode = "polygon", FilterSpeckle = 5, ColorPrecision = 7, PathPrecision = 3 });

        Assert.Equal(expected, string.Join(' ', tracer.Arguments.Skip(4))); // after --input and --output
    }

    /// <summary>Everything is real but vtracer, which keeps its input and writes an empty SVG.</summary>
    private sealed class StandInVtracer(IDependencyPathResolver tools, string help = "") : ICommandExecutor, IDependencyPathResolver
    {
        private readonly CommandExecutor _real = new();

        public byte[]? Input { get; private set; }

        public IReadOnlyList<string> Arguments { get; private set; } = [];

        public Task<string> ResolveAsync(string moduleId, string name, CancellationToken cancellationToken = default) =>
            name == "vtracer" ? Task.FromResult(name) : tools.ResolveAsync(moduleId, name, cancellationToken);

        public async Task<CommandResult> ExecuteAsync(string command, IReadOnlyList<string> argumentList,
            string? workingDirectory = null, CancellationToken cancellationToken = default)
        {
            if (command != "vtracer")
                return await _real.ExecuteAsync(command, argumentList, workingDirectory, cancellationToken);

            if (argumentList is ["--help"])
                return new CommandResult(0, help, "", false);

            Arguments = argumentList;
            string After(string flag) => argumentList[argumentList.ToList().IndexOf(flag) + 1];
            Input = File.Exists(After("--input")) ? await File.ReadAllBytesAsync(After("--input"), cancellationToken) : null;
            await File.WriteAllTextAsync(After("--output"), "<svg/>", cancellationToken);
            return new CommandResult(0, "", "", false);
        }

        public Task<CommandResult> ExecuteAsync(string command, string? arguments = null,
            string? workingDirectory = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CommandResult> ExecuteAsync(CommandDefinition definition,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
