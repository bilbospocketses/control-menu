using ControlMenu.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ControlMenu.Tests.Logging;

public class FileLoggingConfiguratorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _logPath;

    public FileLoggingConfiguratorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "cm-log-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _logPath = Path.Combine(_tempDir, "controlmenu.log");
    }

    public void Dispose()
    {
        // The sink holds its file open, and Windows deletes no open file.
        FileLoggingConfigurator.CloseAndFlush();
        Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void ConfigureFileLogging_WritesEntriesToConfiguredPath()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => FileLoggingConfigurator.AddFileSink(b, _logPath));
        using var provider = services.BuildServiceProvider();
        var logger = provider.GetRequiredService<ILogger<FileLoggingConfiguratorTests>>();

        logger.LogInformation("hello from {Source}", "unit-test");

        // Serilog flushes on dispose; force it.
        FileLoggingConfigurator.CloseAndFlush();

        // Rolling interval = Day → Serilog inserts the date before the extension,
        // so the actual file is `controlmenu<yyyyMMdd>.log`. Verify by directory contents.
        var logFiles = Directory.GetFiles(_tempDir, "controlmenu*.log");
        Assert.NotEmpty(logFiles);
        var contents = File.ReadAllText(logFiles[0]);
        Assert.Contains("hello from", contents);
        Assert.Contains("unit-test", contents);
    }

    [Fact]
    public void AddFileSink_WiresProcessExitFlushExactlyOnce_AcrossRepeatedInits()
    {
        // Re-initializing must not stack a new ProcessExit flush handler each time (and the
        // previous wiring registered none at all, so nothing flushed the file sink at shutdown).
        using (LoggerFactory.Create(b => FileLoggingConfigurator.AddFileSink(b, _logPath))) { }
        using (LoggerFactory.Create(b => FileLoggingConfigurator.AddFileSink(b, _logPath))) { }

        Assert.Equal(1, FileLoggingConfigurator.ProcessExitFlushRegistrations);
    }
}
