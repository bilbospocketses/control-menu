using ControlMenu.Modules.Jellyfin.Services;

namespace ControlMenu.Tests.Modules.Jellyfin;

public class ComposeParserTests : IDisposable
{
    private readonly string _dir;

    public ComposeParserTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "cm-compose-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort */ }
    }

    private string WriteCompose(string content)
    {
        var path = Path.Combine(_dir, "docker-compose.yml");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Parse_ValidCompose_ExtractsContainerConfigAndDbPath()
    {
        // A full path of the system the test runs on: CM reads the db locally.
        var drive = OperatingSystem.IsWindows() ? "C:" : "";
        var path = WriteCompose(
            "services:\n" +
            "  jellyfin:\n" +
            "    container_name: jellyfin\n" +
            "    volumes:\n" +
            $"      - {drive}/srv/jellyfin/config:/config\n" +
            $"      - {drive}/media:/media\n");

        var result = ComposeParser.Parse(path);

        Assert.Null(result.ErrorMessage);
        Assert.Equal("jellyfin", result.ContainerName);
        Assert.Equal($"{drive}/srv/jellyfin/config", result.ConfigHostPath);
        Assert.Equal(Path.Combine($"{drive}/srv/jellyfin/config", "data", "jellyfin.db"), result.DbPath);
    }

    private ComposeParseResult ParseWithContainerNameLine(string line) =>
        ComposeParser.Parse(WriteCompose(
            "services:\n" +
            "  jellyfin:\n" +
            $"    {line}\n" +
            "    volumes:\n" +
            $"      - {_dir}:/config\n"));

    [Theory]
    [InlineData("container_name: jellyfin # main media server")]
    [InlineData("container_name: \"jellyfin\"  # main media server")]
    [InlineData("container_name: 'jellyfin' # it's the main one")]
    [InlineData("container_name: jellyfin")]
    public void Parse_ContainerName_IsReadWithoutQuotesOrComment(string line)
    {
        var result = ParseWithContainerNameLine(line);

        Assert.Null(result.ErrorMessage);
        Assert.Equal("jellyfin", result.ContainerName);
    }

    [Theory]
    [InlineData("container_name:")]
    [InlineData("container_name: # not decided yet")]
    [InlineData("image: jellyfin/jellyfin")]
    public void Parse_NoContainerName_IsNotAnError(string line)
    {
        var result = ParseWithContainerNameLine(line);

        Assert.Null(result.ErrorMessage);
        Assert.Null(result.ContainerName);
        Assert.NotNull(result.DbPath);
    }

    [Theory]
    [InlineData("container_name: foo --all")]
    [InlineData("container_name: ${JELLYFIN_NAME}")]
    [InlineData("container_name: \"jellyfin$|^/other\"")]
    [InlineData("container_name: -jellyfin")]
    public void Parse_ContainerNameDockerWouldNotAccept_ReturnsError(string line)
    {
        var result = ParseWithContainerNameLine(line);

        Assert.Contains("container_name", result.ErrorMessage);
        Assert.Null(result.ContainerName);
        Assert.Null(result.DbPath);
    }

    /// <summary>
    /// A file whose first service, "proxy", has a container name and mounts nothing at /config, and
    /// whose second is Jellyfin. DIR stands for a real folder.
    /// </summary>
    private ComposeParseResult ParseAfterProxy(string jellyfin, string services = "services:") =>
        ComposeParser.Parse(WriteCompose(
            $"{services}\n  proxy:\n    container_name: proxy\n    volumes:\n      - DIR:/etc/proxy\n{jellyfin}\n"
                .Replace("DIR", _dir)));

    private const string Volume = "    volumes:\n      - DIR:/config";

    [Theory]
    [InlineData("  jellyfin:")]
    [InlineData("  jellyfin: # media")]
    [InlineData("  \"jellyfin\":")]
    [InlineData("  'jellyfin': # media")]
    [InlineData("  jellyfin :")]
    [InlineData("  jellyfin:   ")]
    [InlineData("  jellyfin: &media")]
    public void Parse_AServiceNeverGetsTheNameOfTheOneBeforeIt(string key)
    {
        var unnamed = ParseAfterProxy($"{key}\n{Volume}");
        Assert.Null(unnamed.ErrorMessage);
        Assert.Null(unnamed.ContainerName);
        Assert.Equal(_dir, unnamed.ConfigHostPath);

        var named = ParseAfterProxy($"{key}\n    container_name: media\n{Volume}");
        Assert.Null(named.ErrorMessage);
        Assert.Equal("media", named.ContainerName);
    }

    [Theory]
    [InlineData("services: # all of them")]
    [InlineData("\"services\":")]
    [InlineData("services :")]
    public void Parse_TheServicesKeyMayBeWrittenInOtherWays(string services)
    {
        var result = ParseAfterProxy($"  jellyfin:\n{Volume}", services);

        Assert.Null(result.ErrorMessage);
        Assert.Null(result.ContainerName);
        Assert.Equal(_dir, result.ConfigHostPath);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Parse_AnyIndentationSeparatesTheServices(int width)
    {
        string In(int depth, string text) => new string(' ', width * depth) + text + "\n";
        var result = ComposeParser.Parse(WriteCompose(
            "services:\n"
            + In(1, "proxy:") + In(2, "container_name: proxy")
            + In(1, "jellyfin:") + In(2, "volumes:") + In(2, $"- {_dir}:/config")));

        Assert.Null(result.ErrorMessage);
        Assert.Null(result.ContainerName);
        Assert.Equal(_dir, result.ConfigHostPath);
    }

    [Theory]
    [InlineData("volumes:\n  data:\n    container_name: other")]
    [InlineData("volumes: # named ones\n  data:\n    container_name: other")]
    [InlineData("name: media\nx-notes:\n  - DIR:/config\n    container_name: other")]
    [InlineData("x-other: {a: b}\nx-more:\n  container_name: other\n  volumes:\n    - DIR/wrong:/config")]
    public void Parse_WhatFollowsTheServicesDoesNotCount(string after)
    {
        var result = ParseAfterProxy($"  jellyfin:\n    container_name: media\n{Volume}\n{after}");

        Assert.Null(result.ErrorMessage);
        Assert.Equal("media", result.ContainerName);
        Assert.Equal(_dir, result.ConfigHostPath);
    }

    [Theory]
    [InlineData("    labels:\n      container_name: label")]
    [InlineData("    command: |\n      container_name: text\n      volumes:\n      - DIR/wrong:/config")]
    [InlineData("    environment:\n      - NOTE=x\n      - DIR/wrong:/config")]
    public void Parse_OnlyTheServicesOwnLinesCount(string nested)
    {
        var result = ParseAfterProxy($"  jellyfin:\n{Volume}\n{nested}");

        Assert.Null(result.ErrorMessage);
        Assert.Null(result.ContainerName);
        Assert.Equal(_dir, result.ConfigHostPath);
    }

    [Theory]
    [InlineData("      - DIR:/config # data")]
    [InlineData("      - \"DIR:/config\" # data")]
    [InlineData("      - 'DIR:/config:rw' # it's the data")]
    [InlineData("      - DIR:/config/")]
    [InlineData("    - DIR:/config")]
    public void Parse_TheConfigVolumeLine_MayHaveACommentOrQuotes(string line)
    {
        var result = ParseAfterProxy($"  jellyfin:\n    volumes: # all\n{line}");

        Assert.Null(result.ErrorMessage);
        Assert.Equal(_dir, result.ConfigHostPath);
    }

    [Theory]
    [InlineData("  sonarr:\n    container_name: sonarr\n    volumes:\n      - DIR/s:/config")]
    [InlineData("  tv:\n    image: example/sonarr\n    volumes:\n      - DIR/s:/config")]
    public void Parse_OfSeveralServicesWithAConfigFolder_TheOneCalledJellyfinIsTaken(string other)
    {
        // Whichever comes last: many images keep their settings in /config.
        const string jellyfin = "  media:\n    image: jellyfin/jellyfin:10.11\n" + Volume;

        foreach (var order in new[] { $"{other}\n{jellyfin}", $"{jellyfin}\n{other}" })
        {
            var result = ParseAfterProxy(order);
            Assert.Null(result.ErrorMessage);
            Assert.Equal(_dir, result.ConfigHostPath);
            Assert.Null(result.ContainerName);
        }
    }

    [Theory]
    // More than one service it could be, or Jellyfin's own folder written in a form not read here.
    [InlineData("  a:\n" + Volume + "\n  b:\n" + Volume)]
    [InlineData("  jellyfin:\n" + Volume + "\n  jellyfin2:\n" + Volume)]
    [InlineData("  jellyfin:\n    volumes:\n      - type: bind\n        source: DIR\n        target: /config\n  sonarr:\n" + Volume)]
    [InlineData("  jellyfin:\n    volumes: [\"DIR:/config\"]\n  sonarr:\n" + Volume)]
    [InlineData("  jellyfin:\n    volumes: *shared\n  sonarr:\n" + Volume)]
    // The name may be in a part that is not read here.
    [InlineData("  jellyfin:\n    <<: *defaults\n" + Volume)]
    [InlineData("  jellyfin:\n    extends:\n      service: base\n" + Volume)]
    [InlineData("  jellyfin:\n    container_name:\n      media\n" + Volume)]
    [InlineData("  jellyfin:\n    container_name: \"media\" x\n" + Volume)]
    // Not laid out as services with their own lines below them.
    [InlineData("  jellyfin: {container_name: media}\n  b:\n" + Volume)]
    [InlineData("  jellyfin\n" + Volume)]
    [InlineData("\tjellyfin:\n" + Volume)]
    [InlineData(" jellyfin:\n" + Volume)]
    [InlineData("  jellyfin:\n" + Volume + "\n  jellyfin:\n    container_name: media")]
    [InlineData("  jellyfin:\n    container_name: a\n    container_name: b\n" + Volume)]
    [InlineData("  jellyfin:\n" + Volume + "\n---\nservices:\n  jellyfin:\n    container_name: media")]
    [InlineData("  jellyfin:\n" + Volume + "\nservices:\n  b:\n    container_name: media")]
    public void Parse_WhatCannotBeReadWithCertainty_IsAnError(string rest)
    {
        var result = ParseAfterProxy(rest);

        Assert.NotNull(result.ErrorMessage);
        Assert.Null(result.ContainerName);
        Assert.Null(result.DbPath);
    }

    [Fact]
    public void Parse_AnInheritingServiceWithItsOwnName_IsRead()
    {
        var result = ParseAfterProxy($"  jellyfin:\n    <<: *defaults\n    container_name: media\n{Volume}");

        Assert.Null(result.ErrorMessage);
        Assert.Equal("media", result.ContainerName);
    }

    [Fact]
    public void Parse_FileOverSizeCap_ReturnsError_WithoutParsing()
    {
        // > 1 MB; the size guard must reject before reading the file into memory.
        var big = "services:\n" + new string('#', 1_100_000) + "\n";
        var path = WriteCompose(big);

        var result = ComposeParser.Parse(path);

        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("too large", result.ErrorMessage!);
        Assert.Null(result.ConfigHostPath);
    }

    [Fact]
    public void Parse_RelativeConfigHostPath_ReturnsError()
    {
        // A non-fully-qualified host path can't be resolved to the local jellyfin.db, and is
        // rejected as defense-in-depth before it reaches Path.Combine / the sqlite3 sink.
        var path = WriteCompose(
            "services:\n" +
            "  jellyfin:\n" +
            "    container_name: jellyfin\n" +
            "    volumes:\n" +
            "      - ./config:/config\n");

        var result = ComposeParser.Parse(path);

        Assert.NotNull(result.ErrorMessage);
        Assert.Null(result.DbPath);
    }
}
