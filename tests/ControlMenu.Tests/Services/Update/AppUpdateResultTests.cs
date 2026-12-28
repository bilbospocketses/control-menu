using ControlMenu.Common.Update;
using ControlMenu.Services.Update;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace ControlMenu.Tests.Services.Update;

/// <summary>What the app makes of the launcher's note: only the version that runs says whether the
/// update went in.</summary>
public sealed class AppUpdateResultTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "cm-result-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateNoteFile _notes;
    private readonly ListLogger _log = new();

    public AppUpdateResultTests() => _notes = UpdateNoteFile.In(_dataRoot);

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot)) Directory.Delete(_dataRoot, recursive: true);
    }

    private sealed class ListLogger : ILogger<AppUpdateResult>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add($"{logLevel}: {formatter(state, exception)}");
    }

    private AppUpdateResult Read(string runningVersion)
    {
        var result = new AppUpdateResult(_notes, () => runningVersion, _log);
        result.ReadNote();
        return result;
    }

    [Fact]
    public void TheNewVersionRuns_SaysUpdated()
    {
        _notes.Write(new UpdateNote("1.3.2", "1.3.3"));

        var result = Read("1.3.3");

        Assert.True(result.Updated);
        Assert.Equal("Updated to 1.3.3.", result.Message);
        Assert.Equal(["Information: Update: updated from 1.3.2 to 1.3.3"], _log.Lines);
    }

    [Fact]
    public void TheOldVersionRuns_SaysNotInstalled_AndWhereTheLogIs()
    {
        _notes.Write(new UpdateNote("1.3.2", "1.3.3"));

        var result = Read("1.3.2");

        Assert.False(result.Updated);
        Assert.Equal(@"The update to 1.3.3 was not installed. Control Menu is still at 1.3.2. Velopack's log is in %LocalAppData%\velopack.",
            result.Message);
        Assert.Equal([$"Warning: Update: {result.Message}"], _log.Lines);
    }

    [Fact]
    public void AThirdVersionRuns_SaysNotInstalled_AndDoesNotSayStill()
    {
        _notes.Write(new UpdateNote("1.3.2", "1.3.3"));

        var result = Read("1.4.0");

        Assert.False(result.Updated);
        Assert.StartsWith("The update to 1.3.3 was not installed. Control Menu is at 1.4.0.", result.Message);
    }

    [Fact]
    public void AnInstallationThatDidNotStart_SaysWhy()
    {
        _notes.Write(new UpdateNote("1.3.2", null, "No downloaded update was found."));

        var result = Read("1.3.2");

        Assert.False(result.Updated);
        Assert.StartsWith("The update was not installed. Control Menu is still at 1.3.2. No downloaded update was found.", result.Message);
    }

    [Fact]
    public void ABrokenNote_IsLoggedAndDeleted_AndShowsNothing()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_notes.FilePath)!);
        File.WriteAllText(_notes.FilePath, "{ \"toVers");

        var result = Read("1.3.2");

        Assert.Null(result.Message);
        Assert.StartsWith("Warning: ", Assert.Single(_log.Lines));
        Assert.False(File.Exists(_notes.FilePath));
    }

    [Fact]
    public void NoNote_ShowsAndLogsNothing()
    {
        Assert.Null(Read("1.3.2").Message);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public void TheNoteCountsForOneStartOnly()
    {
        _notes.Write(new UpdateNote("1.3.2", "1.3.3"));

        Assert.NotNull(Read("1.3.3").Message);
        Assert.Null(Read("1.3.3").Message);
    }

    [Fact]
    public void TheAppsOwnRegistration_ReadsTheNoteOfItsDataRoot()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
        services.AddControlMenuServices(new TestPathResolver(_dataRoot));
        using var provider = services.BuildServiceProvider();
        _notes.Write(new UpdateNote("0.0.1", "0.0.2"));

        var result = provider.GetRequiredService<AppUpdateResult>();
        result.ReadNote();

        // Not installed here, so the version of the program file stands in.
        var running = typeof(AppUpdateResult).Assembly.GetName().Version!.ToString(3);
        Assert.StartsWith($"The update to 0.0.2 was not installed. Control Menu is at {running}.", result.Message);
        Assert.Same(result, provider.GetRequiredService<AppUpdateResult>());
    }
}
