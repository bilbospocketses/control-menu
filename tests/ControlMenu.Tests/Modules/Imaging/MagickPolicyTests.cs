using System.Xml;
using System.Xml.Linq;
using ControlMenu.Services;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// The app's policy.xml for ImageMagick. Since 7.1.2-38 ImageMagick asks it for the module that reads
/// or writes a format as well, and it refuses whatever the file does not name. The ImageMagick that
/// the other tests run can be older and would not notice, so this reads the file itself.
/// </summary>
[Collection(nameof(ImageServiceCollection))]
public class MagickPolicyTests(ImageServiceFixture fx)
{
    // From `magick -list format`, the second column (7.1.2-18; a build with everything built in shows none).
    private static readonly Dictionary<string, string> ModuleOf = new()
    {
        ["PNG"] = "PNG", ["JPG"] = "JPEG", ["JPEG"] = "JPEG", ["WEBP"] = "WEBP", ["AVIF"] = "HEIC", ["HEIC"] = "HEIC",
        ["TIFF"] = "TIFF", ["BMP"] = "BMP", ["GIF"] = "GIF", ["ICO"] = "ICON", ["SVG"] = "SVG",
    };

    private static readonly IReadOnlyList<(string[] Names, string[] Rights)> Coders = Read();

    private static List<(string[], string[])> Read()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "magick-config", "policy.xml");
        using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        return XDocument.Load(reader).Root!.Elements("policy")
            .Where(policy => (string?)policy.Attribute("domain") == "coder")
            .Select(policy => (((string)policy.Attribute("pattern")!).Trim('{', '}').Split(','), ((string)policy.Attribute("rights")!).Split('|')))
            .ToList();
    }

    /// <summary>As ImageMagick does it: of all lines that fit, the last one counts.</summary>
    private static string[] RightsOf(string name) =>
        Coders.Last(coder => coder.Names.Contains("*") || coder.Names.Contains(name)).Rights;

    public static TheoryData<string> Formats => [.. ModuleOf.Keys];

    [Theory]
    [MemberData(nameof(Formats))]
    public void AFormatThatIsAllowed_IsAllowedTogetherWithItsModule(string format)
    {
        var rights = RightsOf(format);

        Assert.Equal(format == "SVG" ? ["read"] : new[] { "read", "write" }, rights);
        Assert.Equal(rights, RightsOf(ModuleOf[format]));
    }

    [Fact]
    public void NothingElseIsAllowed()
    {
        var allowed = Coders.Where(coder => !coder.Rights.Contains("none")).SelectMany(coder => coder.Names).Order();

        Assert.Equal(ModuleOf.Keys.Concat(ModuleOf.Values).Distinct().Order(), allowed);
        Assert.Equal(["none"], RightsOf("ANYTHING"));
    }

    /// <summary>It is in the same module as ICO, so it must be refused by its own name.</summary>
    [Fact]
    public async Task CUR_StaysRefused()
    {
        Assert.Equal(["none"], RightsOf("CUR"));

        var picture = await fx.Tools.WriteAsync(TestImages.CreatePng(16, 16));
        var cur = Path.Combine(fx.TempRoot, Guid.NewGuid().ToString("N") + ".cur");
        var result = await new CommandExecutor().ExecuteResolvedAsync(fx.Tools, "imaging", "magick", [picture, cur]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("security policy", result.StandardError);
        Assert.False(File.Exists(cur) && new FileInfo(cur).Length > 0, "a cursor was written"); // magick leaves an empty file
    }
}
