using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ControlMenu.Data;
using ControlMenu.Services;
using ControlMenu.Services.Update;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace ControlMenu.Tests;

/// <summary>
/// Starts a web host with the app's own services and pages, in a folder of the test and on a free
/// port of this computer, and asks it over HTTP. Its background services (go2rtc, the network
/// checks) are left out, and so is Velopack, which needs an installed app.
/// </summary>
public sealed class StartedHostTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cm-host-" + Guid.NewGuid().ToString("N"));
    private readonly string _webRoot;
    private readonly string _temp;
    private readonly WarningList _warnings = new();
    private WebApplication? _app;

    public StartedHostTests()
    {
        _webRoot = Path.Combine(_root, "wwwroot");
        _temp = Path.Combine(_root, "temp", "web");
        Directory.CreateDirectory(_webRoot);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // xUnit 2 calls this for IAsyncLifetime only, not for IAsyncDisposable.
    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        // Windows does not delete a database that a pooled connection still holds. Only this one:
        // other tests keep theirs in memory.
        using (var database = new SqliteConnection($"Data Source={new TestPathResolver(_root).GetDbPath()}"))
            SqliteConnection.ClearPool(database);
        Directory.Delete(_root, recursive: true);
    }

    private async Task<HttpClient> StartAsync()
    {
        var paths = new TestPathResolver(_root);
        Directory.CreateDirectory(paths.GetConfigDir());
        Directory.CreateDirectory(paths.GetKeysDir());

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = _root,
            WebRootPath = _webRoot,
            EnvironmentName = Environments.Production,
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_warnings);

        // Only the app's own background services go; the web server is one as well.
        var before = builder.Services.Where(IsBackgroundService).ToHashSet();
        builder.Services.AddControlMenuPages();
        builder.Services.AddControlMenuServices(paths);
        foreach (var added in builder.Services.Where(IsBackgroundService).Where(s => !before.Contains(s)).ToList())
            builder.Services.Remove(added);
        builder.Services.Replace(ServiceDescriptor.Singleton(new Mock<IVelopackUpdateService>().Object));

        _app = builder.Build();
        _app.UseControlMenuPages();

        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<IConfigurationService>()
                .SetSettingAsync("setup-completed", "true");
        }

        await _app.StartAsync();
        return new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    private static bool IsBackgroundService(ServiceDescriptor service) => service.ServiceType == typeof(IHostedService);

    private string Leftover(string name)
    {
        Directory.CreateDirectory(_temp);
        var path = Path.Combine(_temp, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public async Task Start_DeletesThePicturesOfAnEarlierRun()
    {
        var first = Leftover("0123.png");
        var second = Leftover("4567.svg");

        using var client = await StartAsync();

        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await client.GetAsync("/temp/0123.png")).StatusCode);
    }

    [Fact]
    public async Task Start_DeletesOnlyFilesInThatOneFolder()
    {
        Leftover("0123.png");
        var beside = Path.Combine(_webRoot, "icon.png");
        File.WriteAllBytes(beside, [1]);
        var below = Path.Combine(Directory.CreateDirectory(Path.Combine(_temp, "sub")).FullName, "kept.png");
        File.WriteAllBytes(below, [1]);

        using var client = await StartAsync();

        Assert.Empty(Directory.GetFiles(_temp));
        Assert.True(File.Exists(beside));
        Assert.True(File.Exists(below));
    }

    /// <summary>The copies lay in wwwroot/temp once. That is the program folder, where the app no longer writes.</summary>
    [Fact]
    public async Task Start_LeavesTheOldFolderInTheProgramAlone_AndDoesNotServeIt()
    {
        var old = Path.Combine(Directory.CreateDirectory(Path.Combine(_webRoot, "temp")).FullName, "0123.png");
        File.WriteAllBytes(old, [1, 2, 3]);

        using var client = await StartAsync();

        Assert.True(File.Exists(old));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/temp/0123.png")).StatusCode);
    }

    [Fact]
    public async Task Start_MakesTheFolderOfThePageCopies_AndServesWhatComesIntoIt()
    {
        using var client = await StartAsync();
        File.WriteAllBytes(Path.Combine(_temp, "0123.png"), [1, 2, 3]);

        using var response = await client.GetAsync("/temp/0123.png");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal([1, 2, 3], await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>Beside the copies lies what the picture programs work on. Nobody may ask for that.</summary>
    [Theory]
    [InlineData("/temp/imaging/0123.png")]
    [InlineData("/temp/../temp/imaging/0123.png")]
    [InlineData("/temp/%2e%2e/temp/imaging/0123.png")]
    [InlineData("/temp/..%2Fimaging/0123.png")]
    [InlineData("/temp/..%5Cimaging%5C0123.png")]
    [InlineData("/temp/web/0123.png")]
    public async Task TheFolderBesideThePageCopies_IsNotServed(string address)
    {
        var beside = Directory.CreateDirectory(Path.Combine(_root, "temp", "imaging")).FullName;
        File.WriteAllText(Path.Combine(beside, "0123.png"), "beside");
        using var client = await StartAsync();
        File.WriteAllText(Path.Combine(_temp, "0123.png"), "a copy");

        var answer = await AskAsync(client.BaseAddress!, address);

        Assert.StartsWith("HTTP/1.1 404", answer);
        Assert.DoesNotContain("beside", answer);
    }

    /// <summary>Sends the address as it is; HttpClient would work out the dots itself.</summary>
    private static async Task<string> AskAsync(Uri host, string address)
    {
        using var connection = new TcpClient();
        await connection.ConnectAsync(host.Host, host.Port);
        await using var stream = connection.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {address} HTTP/1.1\r\nHost: {host.Authority}\r\nConnection: close\r\n\r\n"));
        using var reader = new StreamReader(stream);
        return await AsyncSignal.ArrivesAsync(reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Start_GoesOn_WhenTheFolderOfThePageCopiesCannotBeMade()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_temp)!);
        File.WriteAllText(_temp, "in the way");

        using var client = await StartAsync();

        Assert.Contains(_warnings.Lines, l => l.Contains(_temp));
        Assert.True((await client.GetAsync("/")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/temp/0123.png")).StatusCode);
    }

    [Fact]
    public async Task Start_WithoutATempFolder_Works()
    {
        using var client = await StartAsync();

        Assert.True((await client.GetAsync("/")).IsSuccessStatusCode);
        Assert.DoesNotContain(_warnings.Lines, l => l.Contains("temp"));
    }

    [Fact]
    public async Task Start_GoesOn_WhenALeftoverCannotBeDeleted()
    {
        var stuck = Leftover("0123.png");

        // Windows keeps an open file; elsewhere the folder decides.
        using var open = OperatingSystem.IsWindows() ? new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_temp, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            using var client = await StartAsync();

            Assert.True(File.Exists(stuck));
            Assert.Contains(_warnings.Lines, l => l.Contains("0123.png"));
            Assert.True((await client.GetAsync("/")).IsSuccessStatusCode);
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// No other website may show the app inside a page of its own. .NET sends this header by itself
    /// as long as the interactive pages compress their WebSocket, which is the default. Nothing in
    /// this app sets it, so this test is what notices when that changes.
    /// </summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/settings/general")]
    public async Task Pages_CannotBeFramedByAnotherSite(string address)
    {
        using var client = await StartAsync();

        using var response = await client.GetAsync(address);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self'", policy);
    }

    [Fact]
    public async Task FileUnblocker_HasItsNameInTheTopBar()
    {
        using var client = await StartAsync();

        var page = await client.GetStringAsync("/utilities/file-unblocker");

        Assert.Matches("""<span class="breadcrumb-current"[^>]*>File Unblocker</span>""", page);
    }

    /// <summary>Keeps warnings and errors, as text.</summary>
    private sealed class WarningList : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Lines.Enqueue($"{formatter(state, exception)} {exception?.Message}");
        }

        public void Dispose() { }
    }
}
