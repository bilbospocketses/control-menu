using System.Net;
using ControlMenu.Common.Paths;
using ControlMenu.Data.Entities;
using ControlMenu.Data.Enums;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Modules.Jellyfin.Workers;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

/// <summary>How each call reaches Jellyfin: the key, the address, and an address that leads on.</summary>
public sealed class JellyfinApiCallTests : IDisposable
{
    private const string Base = "http://jf:8096";
    private const string HexKey = "0123456789abcdef0123456789abcdef";

    private readonly string _root = Directory.CreateTempSubdirectory("cm-jf-").FullName;
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly Mock<IConfigurationService> _config = new();
    private Func<HttpRequestMessage, HttpResponseMessage> _answer = _ => new(HttpStatusCode.OK) { Content = new StringContent("{}") };

    public JellyfinApiCallTests() => _config.Setup(c => c.GetSettingAsync("jellyfin-base-url", null)).ReturnsAsync(Base);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private JellyfinService Service(string key = HexKey)
    {
        _config.Setup(c => c.GetSecretAsync("jellyfin-api-key", null)).ReturnsAsync(key);
        var http = new Mock<IHttpClientFactory>();
        // Only the client that follows no redirect.
        http.Setup(f => f.CreateClient("jellyfin-api")).Returns(() => new HttpClient(new ScriptedHandler(_requests.Add, r => _answer(r)), disposeHandler: false));
        var directories = new Mock<IJellyfinDirectoryResolver>();
        directories.Setup(d => d.GetBackupDirectoryAsync()).ReturnsAsync(_root);
        return new JellyfinService(Mock.Of<ICommandExecutor>(), _config.Object, http.Object, Mock.Of<IDependencyPathResolver>(), directories.Object);
    }

    public static TheoryData<string> Calls => ["people", "image request", "tiles", "users", "card read", "delete", "refresh", "upload", "card check"];

    private async Task CallAsync(string call, string key = HexKey)
    {
        var service = Service(key);
        var api = new JellyfinApiConfig(Base, key, call == "users" ? null : "user-1");
        var card = Path.Combine(_root, "Movies-20260101-000000.png");
        await File.WriteAllBytesAsync(card, [1]);
        await (call switch
        {
            "people" => service.GetPersonsMissingImagesAsync(),
            "image request" => service.TriggerPersonImageDownloadAsync("p", api),
            "tiles" or "users" => service.GetMediaCardTargetsAsync(api),
            "card read" => service.BackupLibraryCardAsync("lib", "Movies", api),
            "delete" => service.DeleteLibraryCardAsync("lib", api),
            "refresh" => service.RefreshLibraryCardAsync("lib", api),
            "upload" => service.RestoreLibraryCardAsync("lib", card, api),
            _ => service.HasLibraryCardAsync("lib", api),
        });
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task EveryCall_CarriesTheKeyInTheOneHeaderBothVersionsTake(string call)
    {
        await Record.ExceptionAsync(() => CallAsync(call)); // what is made of the answer is not looked at here

        var request = _requests[0];
        Assert.Equal($"MediaBrowser Token=\"{HexKey}\"", Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.False(request.Headers.Contains("X-Emby-Token"));
        Assert.DoesNotContain(HexKey, request.RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HexKey, true)]
    [InlineData("a\"b c,d=e+f%41", false)]
    public async Task TheKey_ArrivesAsItIs(string key, bool unchanged)
    {
        await CallAsync("people", key);

        // Jellyfin takes what stands between the quotes and URL-decodes it.
        var header = Assert.Single(_requests[0].Headers.GetValues("Authorization"));
        Assert.StartsWith("MediaBrowser Token=\"", header);
        var sent = header["MediaBrowser Token=\"".Length..^1];
        Assert.EndsWith("\"", header);
        Assert.DoesNotContain('"', sent);
        Assert.Equal(key, WebUtility.UrlDecode(sent));
        Assert.Equal(unchanged, key == sent);
    }

    /// <summary>1.3.2 sent the key as a whole header value, and a web server takes the blanks off the ends of one.</summary>
    [Theory]
    [InlineData(" abc123", "abc123")]
    [InlineData("abc123 ", "abc123")]
    [InlineData(" abc123 ", "abc123")]
    [InlineData("abc123", "abc123")]
    [InlineData("abc 123", "abc%20123")]
    public async Task ABlankAtAnEndOfTheKey_IsNotSent(string saved, string sent)
    {
        await CallAsync("people", saved);

        Assert.Equal($"MediaBrowser Token=\"{sent}\"", Assert.Single(_requests[0].Headers.GetValues("Authorization")));
        _config.Verify(c => c.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never); // the saved one stays
    }

    [Fact]
    public async Task ThePeople_ComeFromPersons()
    {
        await CallAsync("people");

        Assert.Equal($"{Base}/Persons", Assert.Single(_requests).RequestUri!.ToString());
    }

    private static HttpResponseMessage LeadsOn(HttpStatusCode code, string? location)
    {
        var answer = new HttpResponseMessage(code);
        if (location is not null) answer.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return answer;
    }

    private const string ToAnotherServer =
        "Jellyfin's address leads on to https://jf.example:8920. Enter that address in Settings > Jellyfin, then start the job again.";
    private const string ToAnotherPath =
        "Jellyfin's address leads on to another path on the same server. Check the address in Settings > Jellyfin, base path included, then start the job again.";

    public static TheoryData<string, int> Redirects
    {
        get
        {
            var rows = new TheoryData<string, int>();
            foreach (var call in new[] { "people", "image request" })
                foreach (var code in new[] { 301, 302, 303, 307, 308 })
                    rows.Add(call, code);
            foreach (var call in Calls) rows.Add(call, 302);
            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(Redirects))]
    public async Task AnAddressThatLeadsOn_IsNamed_WithoutPathAndQuery(string call, int code)
    {
        _answer = _ => LeadsOn((HttpStatusCode)code, "https://someone@jf.example:8920/secret/path?token=x#y");

        var error = await Assert.ThrowsAsync<JellyfinRedirectException>(() => CallAsync(call));

        Assert.Equal((ToAnotherServer, (HttpStatusCode)code), (error.Message, error.StatusCode));
        Assert.Single(_requests);
    }

    [Theory]
    [InlineData("http://jf:8096/jellyfin/Persons?x=1")]
    [InlineData("http://JF:8096/jellyfin/Persons")]
    [InlineData("/jellyfin/Persons?x=1")]
    public async Task AnAddressThatLeadsOnToTheSameServer_IsNotSentInACircle(string location)
    {
        _answer = _ => LeadsOn(HttpStatusCode.MovedPermanently, location);

        var error = await Assert.ThrowsAsync<JellyfinRedirectException>(() => CallAsync("people"));

        Assert.Equal(ToAnotherPath, error.Message);
    }

    [Fact]
    public async Task ARedirectWithoutAnAddress_IsAFailedRequestLikeAnyOther()
    {
        _answer = _ => LeadsOn(HttpStatusCode.Found, null);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => CallAsync("people"));

        Assert.Equal(HttpStatusCode.Found, error.StatusCode);
    }

    [Fact]
    public async Task ACastCrewJob_EndsAtOnce_WhenTheImageRequestIsLedOn()
    {
        _answer = r => r.Method == HttpMethod.Get
            ? new(HttpStatusCode.OK) { Content = new StringContent("""{"Items":[{"Id":"1","Name":"One"},{"Id":"2","Name":"Two"}]}""") }
            : LeadsOn(HttpStatusCode.Found, "https://jf.example:8920/x");
        var (jobs, jobId) = Job();

        await AsyncSignal.ArrivesAsync(new CastCrewUpdateWorker(Service(), jobs.Object, Mock.Of<IEmailService>(), _config.Object)
            .ExecuteAsync(jobId, CancellationToken.None));

        jobs.Verify(j => j.FailJobAsync(jobId, ToAnotherServer, It.IsAny<string?>()), Times.Once);
        Assert.InRange(_requests.Count(r => r.Method == HttpMethod.Post), 1, 2); // none is asked twice
    }

    [Fact]
    public async Task AMediaCardsJob_EndsBeforeAnythingIsDeleted_WhenTheAddressLeadsOn()
    {
        _answer = _ => LeadsOn(HttpStatusCode.MovedPermanently, "https://jf.example:8920/x");
        var (jobs, jobId) = Job();

        await AsyncSignal.ArrivesAsync(new MediaCardRefreshWorker(Service(), jobs.Object, Mock.Of<IEmailService>(), _config.Object)
            .ExecuteAsync(jobId, ["lib-1", "lib-2"], CancellationToken.None));

        jobs.Verify(j => j.FailJobAsync(jobId, ToAnotherServer, It.IsAny<string?>()), Times.Once);
        Assert.Equal(HttpMethod.Get, Assert.Single(_requests).Method);
    }

    private static (Mock<IBackgroundJobService>, Guid) Job()
    {
        var jobs = new Mock<IBackgroundJobService>();
        var id = Guid.NewGuid();
        jobs.Setup(j => j.GetJobAsync(id)).ReturnsAsync(new Job { Id = id, ModuleId = "jellyfin", JobType = "any", Status = JobStatus.Running });
        return (jobs, id);
    }

    /// <summary>With the app's own registration: at a redirect .NET takes the key's header away and goes on.</summary>
    [Fact]
    public async Task TheAppsOwnClient_FollowsNoRedirect()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
        services.AddControlMenuServices(new TestPathResolver(_root));
        using var provider = services.BuildServiceProvider();
        using var other = new LoopbackHttpServer("200 OK");
        using var server = new LoopbackHttpServer("302 Found", $"Location: http://127.0.0.1:{other.Port}/\r\n");

        using var answer = await provider.GetRequiredService<IHttpClientFactory>().CreateClient("jellyfin-api").GetAsync($"http://127.0.0.1:{server.Port}/Persons");

        Assert.Equal((HttpStatusCode.Found, 0), (answer.StatusCode, other.Requests));
    }
}
