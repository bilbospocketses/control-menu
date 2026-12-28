using Bunit;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages.Settings;

public class JellyfinSettingsSectionTests : BunitContext, IDisposable
{
    // Never created unless a test needs it: the page only counts what is there.
    private readonly string _temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly Mock<IConfigurationService> _config = new();
    private readonly Mock<IJellyfinService> _jellyfin = new();
    private readonly Mock<IJellyfinDirectoryResolver> _directories = new();

    public JellyfinSettingsSectionTests()
    {
        _directories.Setup(d => d.GetBackupDirectoryAsync()).ReturnsAsync(Path.Combine(_temp, "Backups"));
        _directories.Setup(d => d.GetLogDirectoryAsync()).ReturnsAsync(Path.Combine(_temp, "Logs"));
        var moved = DirectoryMigrationResult.Ok(0, []);
        _directories.Setup(d => d.MigrateBackupsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(moved);
        _directories.Setup(d => d.MigrateFilesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(moved);
        _directories.Setup(d => d.GetBackupStats(It.IsAny<string>())).Returns(new BackupDirectoryStats(0, 0));

        Services.AddSingleton(_config.Object);
        Services.AddSingleton(_jellyfin.Object);
        Services.AddSingleton(_directories.Object);
    }

    private void SaveAndParse(IRenderedComponent<JellyfinSettingsSection> cut, string path)
    {
        // A file that cannot be used is reported by the service too, so the old order fails here
        // on what it stored and not on a missing answer.
        _jellyfin.Setup(j => j.ParseComposeFileAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => ComposeParser.Parse(path));
        cut.Find("input[type=text]").Change(path);
        cut.Find("button.btn-primary").Click();
    }

    [Fact]
    public void ComposePath_ThatCannotBeRead_DoesNotReplaceTheStoredOne()
    {
        var cut = Render<JellyfinSettingsSection>();

        SaveAndParse(cut, Path.Combine(_temp, "docker-compse.yml"));

        _config.Verify(c => c.SetSettingAsync("jellyfin-compose-path", It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        Assert.Contains(cut.FindAll(".alert-danger"), a => a.TextContent.Contains("File not found"));
    }

    [Fact]
    public void ComposePath_ThatParses_IsSaved()
    {
        Directory.CreateDirectory(_temp);
        var compose = Path.Combine(_temp, "docker-compose.yml");
        File.WriteAllText(compose, $"services:\n  jellyfin:\n    container_name: jellyfin\n    volumes:\n      - {_temp}:/config\n");
        var cut = Render<JellyfinSettingsSection>();

        SaveAndParse(cut, compose);

        _config.Verify(c => c.SetSettingAsync("jellyfin-compose-path", compose, It.IsAny<string?>()), Times.Once);
        _jellyfin.Verify(j => j.ParseComposeFileAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    /// <summary>The Backups field is the first of the section's table, the Logs field the second.</summary>
    private static void ChangeFolder(IRenderedComponent<JellyfinSettingsSection> cut, int row, string path)
    {
        cut.FindAll(".settings-section-table input")[row].Change(path);
        cut.FindAll(".settings-section-table input")[row].Blur();
    }

    [Fact]
    public void ATrailingSlash_IsTheSameFolder_AndMovesNothing()
    {
        var cut = Render<JellyfinSettingsSection>();

        ChangeFolder(cut, 0, Path.Combine(_temp, "Backups") + Path.DirectorySeparatorChar);
        ChangeFolder(cut, 1, Path.Combine(_temp, "Logs") + Path.DirectorySeparatorChar);

        _directories.Verify(d => d.MigrateBackupsAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _directories.Verify(d => d.MigrateFilesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Fact]
    public void ADifferentCase_IsAnotherFolder_ExceptOnWindows()
    {
        var expected = OperatingSystem.IsWindows() ? Times.Never() : Times.Once();
        var cut = Render<JellyfinSettingsSection>();

        ChangeFolder(cut, 0, Path.Combine(_temp, "backups"));
        ChangeFolder(cut, 1, Path.Combine(_temp, "logs"));

        _directories.Verify(d => d.MigrateBackupsAsync(It.IsAny<string>(), Path.Combine(_temp, "backups")), expected);
        _directories.Verify(d => d.MigrateFilesAsync(It.IsAny<string>(), Path.Combine(_temp, "logs"), "*.log"), expected);
    }

    public new void Dispose()
    {
        base.Dispose();
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true); } catch { /* best effort */ }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("366")]
    public void Retention_OutsideOneTo365_IsRefusedAndNotSaved(string typed)
    {
        var cut = Render<JellyfinSettingsSection>();

        cut.Find("input[type=number]").Change(typed);
        cut.Find("input[type=number]").Blur();

        _config.Verify(c => c.SetSettingAsync("jellyfin-backup-retention-days", It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        Assert.Contains("between 1 and 365 days", cut.Find(".alert-danger").TextContent);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("365")]
    public void Retention_InsideTheRange_IsSaved(string typed)
    {
        var cut = Render<JellyfinSettingsSection>();

        cut.Find("input[type=number]").Change(typed);
        cut.Find("input[type=number]").Blur();

        _config.Verify(c => c.SetSettingAsync("jellyfin-backup-retention-days", typed, It.IsAny<string?>()), Times.Once);
        Assert.Empty(cut.FindAll(".alert-danger"));
    }
}
