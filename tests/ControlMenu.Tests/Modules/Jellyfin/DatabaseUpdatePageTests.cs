using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Modules.Jellyfin.Pages;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

[Collection(nameof(DatabaseUpdate))]
public class DatabaseUpdatePageTests : BunitContext
{
    [Fact]
    public void Steps_overview_names_the_configured_retention_not_a_hard_coded_five()
    {
        // The page said "older than 5 days" while retention has been a Settings field since the
        // Logging, Backup & Retention section shipped -- the copy and the behaviour disagreed for
        // anyone who changed it. The overview reads the setting the cleanup itself reads.
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var config = new Mock<IConfigurationService>();
            config.Setup(c => c.GetSettingAsync("jellyfin-backup-retention-days", It.IsAny<string?>()))
                  .ReturnsAsync("9");
            Services.AddSingleton(config.Object);
            Services.AddSingleton(Mock.Of<IJellyfinService>());
            Services.AddSingleton<IDataPathResolver>(new TestPathResolver(temp));
            Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(temp)));

            var cut = Render<DatabaseUpdate>();

            Assert.Contains("older than 9 days", cut.Markup);
            Assert.DoesNotContain("5 days", cut.Markup);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void Steps_overview_says_nothing_is_removed_when_the_stored_retention_is_below_one_day()
    {
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var config = new Mock<IConfigurationService>();
            config.Setup(c => c.GetSettingAsync("jellyfin-backup-retention-days", It.IsAny<string?>()))
                  .ReturnsAsync("0");
            Services.AddSingleton(config.Object);
            Services.AddSingleton(Mock.Of<IJellyfinService>());
            Services.AddSingleton<IDataPathResolver>(new TestPathResolver(temp));
            Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(temp)));

            var cut = Render<DatabaseUpdate>();

            Assert.Contains("Keeps every backup", cut.Markup);
            Assert.DoesNotContain("older than 0 days", cut.Markup);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_start_that_times_out_claims_the_update_completed_only_when_it_did(bool backedUp, bool updated)
    {
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var jellyfin = new Mock<IJellyfinService>();
            jellyfin.Setup(j => j.PreflightDateUpdateAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
            jellyfin.Setup(j => j.GetContainerIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync("a4cc8b418cca");
            jellyfin.Setup(j => j.StopContainerAsync("a4cc8b418cca", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            jellyfin.Setup(j => j.BackupDatabaseAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(backedUp ? "jellyfin_20260101_000000.db" : null);
            jellyfin.Setup(j => j.UpdateDateCreatedAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(updated);
            jellyfin.Setup(j => j.StartContainerAsync("a4cc8b418cca", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            jellyfin.Setup(j => j.WaitForContainerReadyAsync("a4cc8b418cca", It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(false);

            Services.AddSingleton(Mock.Of<IConfigurationService>());
            Services.AddSingleton(jellyfin.Object);
            Services.AddSingleton<IDataPathResolver>(new TestPathResolver(temp));
            Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(temp)));

            var cut = Render<DatabaseUpdate>();
            await cut.Find("button.btn-primary").ClickAsync(new());

            cut.WaitForAssertionOrHung(() => Assert.Contains("Some steps failed", cut.Markup));
            Assert.Contains("did not report ready", cut.Markup);
            Assert.Equal(updated, cut.Markup.Contains("The database update itself completed"));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Two_matching_containers_are_an_error_and_neither_is_stopped()
    {
        // The real service over a fake docker: what matters is which commands reach it.
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var db = Path.Combine(temp, "jellyfin.db");
            File.WriteAllText(db, "");
            var config = new Mock<IConfigurationService>();
            config.Setup(c => c.GetSettingAsync("jellyfin-db-path", null)).ReturnsAsync(db);
            config.Setup(c => c.GetSettingAsync("jellyfin-container-name", null)).ReturnsAsync("jellyfin");

            var commands = new List<string>();
            var two = new CommandResult(0, "a1b2c3d4e5f6\n0f0f0f0f0f0f\n", "", false);
            var docker = new Mock<ICommandExecutor>();
            docker.Setup(e => e.ExecuteAsync("docker", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string? a, string? _, CancellationToken _) => commands.Add(a!)).ReturnsAsync(two);
            docker.Setup(e => e.ExecuteAsync("docker", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback((string _, IReadOnlyList<string> a, string? _, CancellationToken _) => commands.Add(string.Join(' ', a))).ReturnsAsync(two);

            var directories = new Mock<IJellyfinDirectoryResolver>();
            directories.Setup(d => d.GetBackupDirectoryAsync()).ReturnsAsync(Path.Combine(temp, "backups"));

            Services.AddSingleton(config.Object);
            Services.AddSingleton<IJellyfinService>(new JellyfinService(
                docker.Object, config.Object, Mock.Of<IHttpClientFactory>(), Mock.Of<IDependencyPathResolver>(), directories.Object));
            Services.AddSingleton<IDataPathResolver>(new TestPathResolver(temp));
            Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(temp)));

            var cut = Render<DatabaseUpdate>();
            await cut.Find("button.btn-primary").ClickAsync(new());

            // Whichever way it goes, the run ends with the start button back or the final step set.
            cut.WaitForStateOrHung(() => cut.FindAll("button.btn-primary, .error-panel").Count > 0
                || cut.Markup.Contains("Some steps failed"));
            Assert.DoesNotContain(commands, c => c.StartsWith("stop"));
            Assert.Contains("Could not find Jellyfin Docker container.", cut.Markup);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task A_failed_preflight_never_touches_the_container_and_names_what_is_missing()
    {
        // The routine stopped Jellyfin first and only then found the DB path unset or sqlite3
        // missing, so each misconfigured run took the server offline for nothing.
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var jellyfin = new Mock<IJellyfinService>();
            jellyfin.Setup(j => j.PreflightDateUpdateAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(["sqlite3 is not installed (Settings → Dependencies)."]);

            Services.AddSingleton(Mock.Of<IConfigurationService>());
            Services.AddSingleton(jellyfin.Object);
            Services.AddSingleton<IDataPathResolver>(new TestPathResolver(temp));
            Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(temp)));

            var cut = Render<DatabaseUpdate>();
            await cut.Find("button.btn-primary").ClickAsync(new());

            cut.WaitForAssertionOrHung(() => Assert.Contains("sqlite3 is not installed", cut.Markup));
            jellyfin.Verify(j => j.GetContainerIdAsync(It.IsAny<CancellationToken>()), Times.Never);
            jellyfin.Verify(j => j.StopContainerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            jellyfin.Verify(j => j.BackupDatabaseAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>()), Times.Never);
            // The start button is back, so the run can be retried once the setting is fixed.
            Assert.NotEmpty(cut.FindAll("button.btn-primary"));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task A_failed_backup_skips_the_sql_update_and_still_restarts_the_container()
    {
        // The SQL step used to run whether or not the backup had been written, so a run whose
        // backup failed rewrote the Jellyfin database with nothing to restore from. The container
        // has already been stopped by then, so it must still be started again.
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var jellyfin = new Mock<IJellyfinService>();
            jellyfin.Setup(j => j.PreflightDateUpdateAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
            jellyfin.Setup(j => j.GetContainerIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync("a4cc8b418cca");
            jellyfin.Setup(j => j.StopContainerAsync("a4cc8b418cca", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            jellyfin.Setup(j => j.BackupDatabaseAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string?)null);
            jellyfin.Setup(j => j.StartContainerAsync("a4cc8b418cca", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            jellyfin.Setup(j => j.WaitForContainerReadyAsync("a4cc8b418cca", It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(true);

            Services.AddSingleton(Mock.Of<IConfigurationService>());
            Services.AddSingleton(jellyfin.Object);
            Services.AddSingleton<IDataPathResolver>(new TestPathResolver(temp));
            Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(Mock.Of<IConfigurationService>(), new TestPathResolver(temp)));

            var cut = Render<DatabaseUpdate>();
            await cut.Find("button.btn-primary").ClickAsync(new());

            cut.WaitForAssertionOrHung(() => Assert.Contains("Some steps failed", cut.Markup));
            jellyfin.Verify(j => j.UpdateDateCreatedAsync(It.IsAny<OperationLogger?>(), It.IsAny<CancellationToken>()), Times.Never);
            jellyfin.Verify(j => j.StartContainerAsync("a4cc8b418cca", It.IsAny<CancellationToken>()), Times.Once);
            Assert.Contains("Skipped: no backup was taken", cut.Markup);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
