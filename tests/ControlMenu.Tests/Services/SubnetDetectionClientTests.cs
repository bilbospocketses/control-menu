using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Services;

public class SubnetDetectionClientTests
{
    private readonly Mock<IConfigurationService> _mockConfig = new();
    private readonly WsScrcpyService _wsScrcpy;

    public SubnetDetectionClientTests()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _mockConfig.Object);
        var provider = services.BuildServiceProvider();
        _wsScrcpy = new WsScrcpyService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new Mock<IHttpClientFactory>().Object,
            NullLogger<WsScrcpyService>.Instance);
    }

    private async Task ConfigureExternalAsync(string baseUrl)
    {
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-mode", It.IsAny<string?>())).ReturnsAsync("external");
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-url", It.IsAny<string?>())).ReturnsAsync(baseUrl);
        await _wsScrcpy.StartAsync(CancellationToken.None);
    }

    private static Mock<IHttpClientFactory> FactoryFor(HttpMessageHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler));
        return factory;
    }

    [Fact]
    public async Task Detect_ReturnsSubnet_OnSuccess()
    {
        await ConfigureExternalAsync("http://localhost:8000");
        var handler = new MockHttpHandler("{\"cidr\":\"192.168.1.0/24\",\"hostCount\":254,\"source\":\"gateway\"}");
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(handler).Object, _wsScrcpy));
        var detected = await client.DetectAsync();
        Assert.NotNull(detected);
        Assert.Equal("192.168.1.0/24", detected!.Cidr);
        Assert.Equal(254, detected.HostCount);
        Assert.Equal("gateway", detected.Source);
    }

    [Fact]
    public async Task Detect_ReturnsNull_OnNon2xx()
    {
        await ConfigureExternalAsync("http://localhost:8000");
        var handler = new MockHttpHandler("", System.Net.HttpStatusCode.ServiceUnavailable);
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(handler).Object, _wsScrcpy));
        Assert.Null(await client.DetectAsync());
    }

    [Fact]
    public async Task Detect_ReturnsNull_WhenTheServerCannotTell()
    {
        // What a ws-scrcpy-web in a container answers: it only sees the network of the container.
        await ConfigureExternalAsync("http://localhost:8000");
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(new MockHttpHandler("{\"container\":true}")).Object, _wsScrcpy));
        Assert.Null(await client.DetectAsync());
    }

    [Fact]
    public async Task Detect_ReturnsNull_OnException()
    {
        await ConfigureExternalAsync("http://localhost:8000");
        var handler = new ThrowingHttpHandler();
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(handler).Object, _wsScrcpy));
        Assert.Null(await client.DetectAsync());
    }

    [Fact]
    public async Task Detect_ReturnsNull_OnServerReturnsJsonNull()
    {
        // ws-scrcpy-web's SubnetDetector returns null when no subnet can be detected.
        await ConfigureExternalAsync("http://localhost:8000");
        var handler = new MockHttpHandler("null");
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(handler).Object, _wsScrcpy));
        Assert.Null(await client.DetectAsync());
    }

    [Fact]
    public async Task Detect_TrimsTrailingSlash()
    {
        // BaseUrl with trailing slash shouldn't produce //api/... in the request URL.
        // Verify by capturing the request URI via a probing handler.
        await ConfigureExternalAsync("http://localhost:8000/");
        string? capturedUrl = null;
        var handler = new CapturingHttpHandler(req => { capturedUrl = req.RequestUri?.ToString(); });
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(handler).Object, _wsScrcpy));
        await client.DetectAsync();
        Assert.Equal("http://localhost:8000/api/devices/scan/subnet", capturedUrl);
    }

    [Fact]
    public async Task Detect_UsesTheUrlConfiguredNow_NotTheOneCachedAtStartup()
    {
        // The URL is a Settings field that changes while the app runs. Reading the value cached
        // at StartAsync sent subnet detection to the old address until the process restarted.
        await ConfigureExternalAsync("http://localhost:8000");
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-url", It.IsAny<string?>()))
                   .ReturnsAsync("http://localhost:9100");

        string? capturedUrl = null;
        var handler = new CapturingHttpHandler(req => { capturedUrl = req.RequestUri?.ToString(); });
        var client = new SubnetDetectionClient(new WsScrcpyAccess(FactoryFor(handler).Object, _wsScrcpy));
        await client.DetectAsync();

        Assert.Equal("http://localhost:9100/api/devices/scan/subnet", capturedUrl);
    }

    private const string Network = "{\"cidr\":\"192.168.1.0/24\",\"hostCount\":254,\"source\":\"gateway\"}";

    private SubnetDetectionClient ClientFor(FakeWsScrcpyWeb server)
    {
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-url", It.IsAny<string?>())).ReturnsAsync(server.Url);
        return new SubnetDetectionClient(WsScrcpyAccessTests.Provider(_mockConfig.Object).GetRequiredService<WsScrcpyAccess>());
    }

    [Fact]
    public async Task Detect_GetsInWithTheToken()
    {
        await using var server = FakeWsScrcpyWeb.Start();
        server.Json = Network;
        var client = ClientFor(server);

        Assert.Equal("192.168.1.0/24", (await client.DetectAsync())?.Cidr);
        Assert.Null(client.Refusal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Detect_Refused_ReturnsNull_AndSaysWhy(bool signIn)
    {
        await using var server = FakeWsScrcpyWeb.Start();
        server.Json = Network;
        server.RequiresSignIn = signIn;
        server.RefusesAll = !signIn;
        var client = ClientFor(server);

        Assert.Null(await client.DetectAsync());
        Assert.Equal(WsScrcpyAccessTests.RefusalOf(server.Url), client.Refusal);
    }

    [Fact]
    public async Task Detect_AfterARefusal_TheNextGoodCallClearsIt()
    {
        await using var server = FakeWsScrcpyWeb.Start();
        server.Json = Network;
        server.RefusesAll = true;
        var client = ClientFor(server);
        await client.DetectAsync();
        Assert.NotNull(client.Refusal);
        server.RefusesAll = false;

        Assert.NotNull(await client.DetectAsync());
        Assert.Null(client.Refusal);
    }
}

// Small inline helper for the URL-capture test. Local to this file.
internal sealed class CapturingHttpHandler : HttpMessageHandler
{
    private readonly Action<HttpRequestMessage> _capture;
    public CapturingHttpHandler(Action<HttpRequestMessage> capture) { _capture = capture; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _capture(request);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }
}
