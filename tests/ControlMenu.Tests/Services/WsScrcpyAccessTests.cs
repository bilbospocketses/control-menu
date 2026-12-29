using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Services;

public sealed class WsScrcpyAccessTests : IAsyncLifetime
{
    private const string Api = "/api/devices/scan/subnet";
    private const string Socket = "/ws-scan";

    private readonly FakeWsScrcpyWeb _server = FakeWsScrcpyWeb.Start();
    private readonly Mock<IConfigurationService> _config = new();
    private readonly ServiceProvider _services;
    private readonly WsScrcpyAccess _sut;

    public WsScrcpyAccessTests()
    {
        UseAddress(_server.Url);
        _services = Provider(_config.Object);
        _sut = _services.GetRequiredService<WsScrcpyAccess>();
    }

    /// <summary>The access with its client as the app registers them.</summary>
    internal static ServiceProvider Provider(IConfigurationService config)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => config);
        services.AddSingleton<WsScrcpyService>();
        services.AddWsScrcpyAccess();
        return services.BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _server.DisposeAsync();
    }

    private void UseAddress(string url) =>
        _config.Setup(c => c.GetSettingAsync("wsscrcpy-url", It.IsAny<string?>())).ReturnsAsync(url);

    private async Task CallAsync(bool socket)
    {
        if (socket)
        {
            using var ws = await AsyncSignal.ArrivesAsync(_sut.ConnectAsync(Socket));
            Assert.Equal(WebSocketState.Open, ws.State);
        }
        else
        {
            using var response = await AsyncSignal.ArrivesAsync(_sut.GetAsync(Api));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static string PathOf(bool socket) => socket ? Socket : Api;
    private IEnumerable<(string, string?)> Seen(FakeWsScrcpyWeb? server = null) =>
        (server ?? _server).Requests.Select(r => (r.PathAndQuery, r.Cookie));

    [Theory, InlineData(false), InlineData(true)]
    public async Task TheFirstCall_FetchesTheToken_AndGetsIn(bool socket)
    {
        await CallAsync(socket);

        Assert.Equal([("/", null), (PathOf(socket), "ws_scrcpy_token=first-token")], Seen());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task TheSecondCall_UsesTheSameToken(bool socket)
    {
        await CallAsync(socket);
        await CallAsync(socket);

        Assert.Equal(["/", PathOf(socket), PathOf(socket)], _server.Requests.Select(r => r.PathAndQuery));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task AfterARestart_ItFetchesTheTokenOnceMore_AndGetsIn(bool socket)
    {
        await CallAsync(socket);
        _server.Token = "second-token";

        await CallAsync(socket);

        Assert.Equal(
            [
                ("/", null), (PathOf(socket), "ws_scrcpy_token=first-token"),
                (PathOf(socket), "ws_scrcpy_token=first-token"), ("/", null), (PathOf(socket), "ws_scrcpy_token=second-token"),
            ], Seen());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task ARefusalThatStays_IsToldInWords_AfterOneMoreTry(bool socket)
    {
        _server.RefusesAll = true;

        var error = await Assert.ThrowsAsync<WsScrcpyRefusedException>(() => CallAsync(socket));

        Assert.Equal(RefusalOf(_server.Url), error.Message);
        Assert.Equal(["/", PathOf(socket), "/", PathOf(socket)], _server.Requests.Select(r => r.PathAndQuery));
    }

    internal static string RefusalOf(string url) =>
        $"ws-scrcpy-web at {url} does not let Control Menu in. If sign-in is switched on there, Control Menu cannot search for devices or read their details through it yet.";

    [Theory, InlineData(false), InlineData(true)]
    public async Task AnOldVersionWithoutAToken_WorksWithoutACookie(bool socket)
    {
        _server.Token = null;

        await CallAsync(socket);

        Assert.Equal([("/", null), (PathOf(socket), null)], Seen());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task AnotherAddress_NeverGetsTheOldToken(bool socket)
    {
        await using var other = FakeWsScrcpyWeb.Start();
        other.Token = "other-token";
        await CallAsync(socket);
        UseAddress(other.Url);

        await CallAsync(socket);

        Assert.Equal([("/", null), (PathOf(socket), "ws_scrcpy_token=other-token")], Seen(other));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task NobodyThere_IsAnHttpRequestException_NotARefusal(bool socket)
    {
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        UseAddress($"http://127.0.0.1:{((IPEndPoint)closed.LocalEndpoint).Port}");
        closed.Stop();

        await Assert.ThrowsAsync<HttpRequestException>(() => CallAsync(socket));
    }

    [Fact]
    public async Task A401_IsARefusal_WithoutASecondTry()
    {
        _server.RequiresSignIn = true;

        var error = await Assert.ThrowsAsync<WsScrcpyRefusedException>(() => CallAsync(socket: false));

        Assert.Equal(RefusalOf(_server.Url), error.Message);
        Assert.Equal(["/", Api], _server.Requests.Select(r => r.PathAndQuery));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task APathInTheAddress_Stays(bool socket)
    {
        UseAddress(_server.Url + "/api/behind-a-proxy/");
        _server.Token = null;

        await CallAsync(socket);

        Assert.Equal("/api/behind-a-proxy" + PathOf(socket), _server.Requests[^1].PathAndQuery);
    }
}
