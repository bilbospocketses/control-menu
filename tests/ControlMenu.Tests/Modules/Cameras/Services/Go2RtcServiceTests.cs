using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Modules.Cameras.Services;

public class Go2RtcServiceTests
{
    [Fact]
    public void TryBuildStreamLine_PercentEncodesCredentialMetacharacters()
    {
        // A password with @ : / ? must be encoded so it can't restructure the RTSP URL or
        // inject a go2rtc YAML line.
        var line = Go2RtcService.TryBuildStreamLine(null, "192.168.1.10", 554, "admin", "p@ss:w/rd?", out var skip);
        Assert.Null(skip);
        Assert.Equal("rtsp://admin:p%40ss%3Aw%2Frd%3F@192.168.1.10:554", line);
    }

    [Fact]
    public void TryBuildStreamLine_UsesRtspStreamUrl_ReplacingItsCredentials()
    {
        var line = Go2RtcService.TryBuildStreamLine(
            "rtsp://old:creds@10.0.0.5:8554/Streaming/Channels/101", "192.168.1.10", 554, "admin", "secret", out var skip);
        Assert.Null(skip);
        // The host in the stored URL came from the device. The login only ever goes to the camera's
        // own address.
        Assert.Equal("rtsp://admin:secret@192.168.1.10:8554/Streaming/Channels/101", line);
    }

    [Theory]
    [InlineData("rtsp://192.168.1.10/a${PATH}b")]
    [InlineData("rtsp://192.168.1.10/a?x=${PATH}&y=${NAME:default}")]
    [InlineData("rtsp://192.168.1.10/a$%7BPATH%7D")]
    public void TryBuildStreamLine_LetsNoVariableIntoTheConfig(string url)
    {
        // go2rtc replaces ${NAME} anywhere in its config by an environment value.
        var line = Go2RtcService.TryBuildStreamLine(url, "192.168.1.10", 554, "${USER}", "p${PATH}", out var skip);
        Assert.Null(skip);
        Assert.DoesNotContain("{", line);
    }

    [Fact]
    public void TryBuildStreamLine_KeepsRtsps()
    {
        var line = Go2RtcService.TryBuildStreamLine(
            "rtsps://192.168.1.10:322/live", "192.168.1.10", 554, "admin", "secret", out var skip);
        Assert.Null(skip);
        Assert.Equal("rtsps://admin:secret@192.168.1.10:322/live", line);
    }

    [Theory]
    [InlineData("exec://192.168.1.10:554/cmd")]
    [InlineData("echo://192.168.1.10/cmd")]
    [InlineData("http://192.168.1.10/video.mjpg")]
    public void TryBuildStreamLine_Skips_WhenTheSchemeIsNotRtsp(string url)
    {
        var line = Go2RtcService.TryBuildStreamLine(url, "192.168.1.10", 554, "admin", "secret", out var skip);
        Assert.Null(line);
        Assert.Contains("rtsp", skip);
    }

    [Theory]
    [InlineData("rtsp://192.168.1.10/stream1?channel=1&subtype=0", 554, "rtsp://admin:secret@192.168.1.10:554/stream1?channel=1&subtype=0")]
    [InlineData("rtsp://192.168.1.10/stream1", 8554, "rtsp://admin:secret@192.168.1.10:8554/stream1")]
    public void TryBuildStreamLine_UsesTheCameraPort_WhenTheUrlNamesNone(string url, int port, string expected)
    {
        // System.Uri knows no default port for rtsp, so Uri.Port is -1 here.
        var line = Go2RtcService.TryBuildStreamLine(url, "192.168.1.10", port, "admin", "secret", out var skip);
        Assert.Null(skip);
        Assert.Equal(expected, line);
    }

    [Theory]
    [InlineData("fd00::5")]
    [InlineData("[fd00::5]")]
    [InlineData(" fd00::5 ")]
    public void TryBuildStreamLine_StillWorks_ForAnIPv6CameraAddress(string ip)
    {
        var line = Go2RtcService.TryBuildStreamLine(
            "rtsp://[fd00::5]:554/stream1", ip, 554, "admin", "secret", out var skip);
        Assert.Null(skip);
        Assert.Equal("rtsp://admin:secret@[fd00::5]:554/stream1", line);
    }

    [Fact]
    public void BuildConfig_ListensOnThisComputerOnly_AndServesOnlyTheCameraPage()
    {
        // Pinned as a whole: go2rtc opens 1984, 8554 and 8555 on every address unless told not to,
        // and anything that reaches its API can start programs. A missing line opens it again.
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");

        var yaml = Go2RtcService.BuildConfig([(id, "rtsp://admin:secret@192.168.1.10:554/stream1")]);

        Assert.Equal("""
            streams:
              camera-11111111222233334444555555555555: 'rtsp://admin:secret@192.168.1.10:554/stream1'

            """.ReplaceLineEndings("\n"), yaml.ReplaceLineEndings("\n"));
        Assert.Equal(
            "{app: {modules: [api, ws, rtsp, webrtc, mp4, mjpeg]}, " +
            "api: {listen: '127.0.0.1:1984', allow_paths: ['/', '/api/ws'], " +
            "tls_listen: '', unix_listen: '', static_dir: '', origin: ''}, " +
            "rtsp: {listen: ''}, " +
            "webrtc: {listen: '127.0.0.1:8555', candidates: [], ice_servers: [], filters: {loopback: true, ips: ['127.0.0.1']}}}",
            Go2RtcService.Limits);
    }

    // What a camera names, or a person types, stays one quoted text on one line of the file. Otherwise
    // go2rtc could not read the file, or would read something else in it.
    [Theory]
    [InlineData("/live:", "/live:")]
    [InlineData("/live: x", "/live:%20x")]
    [InlineData("/it's", "/it''s")]
    [InlineData("/' #", "/''%20")]
    [InlineData("/live\napi: x", "/live%0Aapi:%20x")]
    [InlineData("/live\r\n---\r\n", "/live%0D%0A---")]
    [InlineData("/live#video=copy", "/live")] // go2rtc would read options after a #
    [InlineData("/live?a=1#backchannel=1", "/live?a=1")]
    [InlineData("/%23x", "/%23x")]
    public void TheStreamAddressStaysOneQuotedText(string path, string written)
    {
        Assert.Equal($"streams:\n  camera-{Guid.Empty:N}: 'rtsp://admin:secret@192.168.1.10:554{written}'\n",
            FileWith("rtsp://192.168.1.10" + path, "192.168.1.10", "admin", "secret"));
    }

    [Theory]
    [InlineData("a'b", "x:", "a%27b", "x%3A")]
    [InlineData("a: b", "x #y", "a%3A%20b", "x%20%23y")]
    [InlineData("a\nb", "'\"\r\n---", "a%0Ab", "%27%22%0D%0A---")]
    [InlineData("${A}", "{[&*!|>%@`", "%24%7BA%7D", "%7B%5B%26%2A%21%7C%3E%25%40%60")]
    public void TheLoginStaysInTheQuotedText(string user, string password, string writtenUser, string writtenPassword)
    {
        Assert.Equal($"streams:\n  camera-{Guid.Empty:N}: 'rtsp://{writtenUser}:{writtenPassword}@192.168.1.10:554'\n",
            FileWith(null, "192.168.1.10", user, password));
    }

    [Theory]
    [InlineData("cam:", "cam:")]
    [InlineData("cam'", "cam''")]
    [InlineData("cam#x", "cam#x")]
    public void TheAddressFieldStaysInTheQuotedText(string ip, string written)
    {
        Assert.Equal($"streams:\n  camera-{Guid.Empty:N}: 'rtsp://admin:secret@{written}:554'\n",
            FileWith(null, ip, "admin", "secret"));
    }

    private static string FileWith(string? url, string ip, string user, string password)
    {
        var address = Go2RtcService.TryBuildStreamLine(url, ip, 554, user, password, out var skip);
        Assert.Null(skip);
        return Go2RtcService.BuildConfig([(Guid.Empty, address!)]).ReplaceLineEndings("\n");
    }

    [Fact]
    public void BaseUrl_NamesTheAddressGo2RtcListensOn()
    {
        // Not "localhost": that can lead to [::1], where go2rtc does not listen.
        Assert.Equal("http://127.0.0.1:1984", BuildService(new Mock<IDependencyPathResolver>().Object).BaseUrl);
    }

    [Fact]
    public void TryBuildStreamLine_Skips_WhenRtspStreamUrlIsInvalid()
    {
        var line = Go2RtcService.TryBuildStreamLine("not a url", "192.168.1.10", 554, "admin", "secret", out var skip);
        Assert.Null(line);
        Assert.NotNull(skip);
    }

    [Theory]
    [InlineData("192.168.1.10 evil")]
    [InlineData("10.0.0.5\nexec: something")]
    [InlineData("10.0.0.5\u0085x")] // a line break for YAML
    [InlineData("10.0.0.5\u2028x")] // this one too
    [InlineData("10.0.0.5\u0001x")] // not allowed in YAML at all
    public void TryBuildStreamLine_Skips_WhenHostCarriesWhitespace(string ip)
    {
        var line = Go2RtcService.TryBuildStreamLine(null, ip, 554, "admin", "secret", out var skip);
        Assert.Null(line);
        Assert.NotNull(skip);
    }

    [Fact]
    public async Task FindExecutableAsync_ReturnsNull_WhenGo2RtcNotInstalled()
    {
        var resolver = new Mock<IDependencyPathResolver>();
        resolver.Setup(r => r.ResolveAsync("cameras", "go2rtc", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new DependencyNotInstalledException("cameras", "go2rtc", @"C:\deps\go2rtc.exe"));

        var path = await BuildService(resolver.Object).FindExecutableAsync();

        Assert.Null(path);
    }

    [Fact]
    public async Task FindExecutableAsync_ReturnsResolvedPath_WhenInstalled()
    {
        var resolver = new Mock<IDependencyPathResolver>();
        resolver.Setup(r => r.ResolveAsync("cameras", "go2rtc", It.IsAny<CancellationToken>()))
                .ReturnsAsync(@"C:\deps\go2rtc\go2rtc.exe");

        var path = await BuildService(resolver.Object).FindExecutableAsync();

        Assert.Equal(@"C:\deps\go2rtc\go2rtc.exe", path);
    }

    private static Go2RtcService BuildService(IDependencyPathResolver resolver)
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(p => p.GetService(typeof(IDependencyPathResolver))).Returns(resolver);
        var scope = new Mock<IServiceScope>();
        scope.Setup(s => s.ServiceProvider).Returns(provider.Object);
        var scopeFactory = new Mock<IServiceScopeFactory>();
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        var lifetime = new Mock<IHostApplicationLifetime>();
        lifetime.Setup(l => l.ApplicationStopping).Returns(CancellationToken.None);

        return new Go2RtcService(
            scopeFactory.Object,
            NullLogger<Go2RtcService>.Instance,
            new Mock<ICameraChangeNotifier>().Object,
            lifetime.Object,
            new TestPathResolver(Path.GetTempPath()));
    }
}
