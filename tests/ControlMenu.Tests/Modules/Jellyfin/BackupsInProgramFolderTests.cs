using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Services.Update;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

/// <summary>An update deletes <c>current</c>. What of the user's backups is in there must stop it.</summary>
public sealed class BackupsInProgramFolderTests : IDisposable
{
    private const string Database = "jellyfin_20260101_000000.db";
    private static readonly string Card = Path.Combine("media-cards", "Movies-20260101-000000.png");

    private readonly string _root = Directory.CreateTempSubdirectory("cm-inside-").FullName;
    private readonly InstalledPathResolver _paths;
    private readonly string _current;
    private readonly string _chosen;
    private readonly Mock<IConfigurationService> _config = new();
    private string? _link;

    public BackupsInProgramFolderTests()
    {
        _paths = new InstalledPathResolver(Path.Combine(_root, "program"), Path.Combine(_root, "data"));
        _current = _paths.GetCurrentDir();
        _chosen = Path.Combine(_root, "chosen");
        Put(_current, "ControlMenu.exe", "a stand-in");
        Put(_current, Path.Combine("wwwroot", "images", "logo.png"), "a stand-in");
        SettingIs(_chosen);
    }

    public void Dispose()
    {
        if (Directory.Exists(_link)) Directory.Delete(_link); // the link, not what it leads to: the call below fails on a junction
        Directory.Delete(_root, recursive: true);
    }

    private static void Put(string folder, string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
        File.WriteAllText(Path.Combine(folder, name), content);
    }

    private void SettingIs(string? folder) =>
        _config.Setup(c => c.GetSettingAsync("jellyfin-backup-directory", null)).ReturnsAsync(folder);

    private Task<string?> LookAsync()
    {
        var services = new ServiceCollection();
        services.AddScoped<IJellyfinDirectoryResolver>(_ => new JellyfinDirectoryResolver(_config.Object, _paths));
        return new BackupsInProgramFolder(_paths, services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()).ObstacleAsync();
    }

    [Fact]
    public async Task WithoutBackups_NothingIsInTheWay()
    {
        Assert.Null(await LookAsync());
    }

    [Theory]
    [InlineData("MyBackups")]
    [InlineData("")]
    [InlineData("a/b/c")]
    public async Task ADatabaseBackup_IsInTheWay_AlthoughTheSettingPointsElsewhere(string folder)
    {
        folder = Path.GetFullPath(Path.Combine(_current, folder)).TrimEnd(Path.DirectorySeparatorChar);
        Put(folder, Database, "a database");

        var obstacle = await LookAsync();

        Assert.StartsWith($"There are Jellyfin backups in {folder}, and an update deletes that folder.", obstacle);
        Assert.Contains("In Settings → Jellyfin, enter a folder for Backups outside the program folder", obstacle);
        Assert.Contains("move the files yourself", obstacle);
    }

    [Fact]
    public async Task ACardBackup_IsInTheWay()
    {
        Put(Path.Combine(_current, "MyBackups"), Card, "a card");

        Assert.StartsWith($"There are Jellyfin backups in {Path.Combine(_current, "MyBackups", "media-cards")},", await LookAsync());
    }

    [Theory]
    [InlineData("MyLogs/db-update_20260101_000000.log")]
    [InlineData("MyBackups/jellyfin.db")]
    [InlineData("MyBackups/library.db")]
    [InlineData("MyBackups/jellyfin_20260101_000000.db.0123456789abcdef0123456789abcdef.partial")]
    public async Task LogsAndWhatIsNoBackup_AreNotInTheWay(string file)
    {
        Put(_current, file, "something");

        Assert.Null(await LookAsync());
    }

    [Fact]
    public async Task AnOldCopy_WhoseTwinIsInTheFolderThatIsUsedNow_IsNotInTheWay()
    {
        foreach (var folder in new[] { Path.Combine(_current, "MyBackups"), _chosen })
        {
            Put(folder, Database, "a database");
            Put(folder, Card, "a card");
        }

        Assert.Null(await LookAsync());
    }

    [Theory]
    [InlineData("a databasE")]
    [InlineData(null)]
    public async Task AnOldCopy_WhoseTwinIsDifferentOrMissing_IsInTheWay(string? twin)
    {
        Put(Path.Combine(_current, "MyBackups"), Database, "a database");
        Put(_chosen, "jellyfin_20260102_000000.db", "a database"); // the same content under another name is another backup
        if (twin is not null) Put(_chosen, Database, twin);

        Assert.NotNull(await LookAsync());
    }

    private static string[] AllIn(string folder) =>
        Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The folder that is set leads into the program folder by another name, as a junction or a
    /// mapped drive does. Then every backup looks like its own twin, and it is the only one.</summary>
    [Fact]
    public async Task TheSameFolderUnderAnotherName_ProtectsNothing()
    {
        var old = Path.Combine(_current, "MyBackups");
        Put(old, Database, "the only one");
        MakeLink(_chosen, old);

        Assert.StartsWith($"There are Jellyfin backups in {old},", await LookAsync());

        Assert.Equal([Path.Combine(old, Database)], AllIn(old)); // and nothing is left of the probe
    }

    [Fact]
    public async Task TheSameCardFolderUnderAnotherName_ProtectsNothing()
    {
        var old = Path.Combine(_current, "MyBackups");
        Put(old, Card, "the only one");
        Directory.CreateDirectory(_chosen); // a folder of its own; only the cards in it lead back
        MakeLink(Path.Combine(_chosen, "media-cards"), Path.Combine(old, "media-cards"));

        Assert.StartsWith($"There are Jellyfin backups in {Path.Combine(old, "media-cards")},", await LookAsync());

        Assert.Equal([Path.Combine(old, Card)], Directory.GetFiles(old, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ATwinIsProvenByAProbe_ThatIsGoneAfterwards()
    {
        foreach (var folder in new[] { Path.Combine(_current, "MyBackups"), _chosen })
        {
            Put(folder, Database, "a database");
            Put(folder, Card, "a card");
        }
        var before = AllIn(_root);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var watch = new FileSystemWatcher(_chosen) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName };
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watch.Created += (_, e) =>
        {
            seen.Enqueue(e.FullPath);
            if (seen.Count == 2) both.TrySetResult();
        };
        watch.EnableRaisingEvents = true;

        Assert.Null(await LookAsync());

        await AsyncSignal.ArrivesAsync(both.Task);
        Assert.Equal(new[] { _chosen, Path.Combine(_chosen, "media-cards") }.Order(), seen.Select(Path.GetDirectoryName).Order());
        // Should one ever stay behind, nothing takes it for a backup, and the app clears it later.
        Assert.All(seen, probe => Assert.True(PartialBackup.Is(probe), probe));
        Assert.Equal(before, AllIn(_root));
    }

    [Fact]
    public async Task WhereNoProbeCanBeWritten_ThereIsNoTwin()
    {
        var old = Path.Combine(_current, "MyBackups");
        Put(old, Database, "a database");
        Put(_chosen, Database, "a database");
        WriteProtect(_chosen, true);
        try
        {
            Assert.StartsWith($"There are Jellyfin backups in {old},", await LookAsync());
        }
        finally
        {
            WriteProtect(_chosen, false);
        }
        Assert.Equal([Path.Combine(_chosen, Database)], AllIn(_chosen));
    }

    [Fact]
    public async Task ATwinInTheProgramFolder_ProtectsNothing()
    {
        var used = Path.Combine(_current, "MyBackups");
        SettingIs(used);
        Put(used, Database, "a database");

        Assert.NotNull(await LookAsync());
    }

    [Fact]
    public async Task AFolderThatCannotBeRead_IsInTheWay_AndIsNamed()
    {
        var closed = Directory.CreateDirectory(Path.Combine(_current, "closed")).FullName;
        Close(closed, true);
        try
        {
            var obstacle = await LookAsync();

            Assert.StartsWith($"The folder {closed} cannot be read", obstacle);
            Assert.Contains("Have an administrator look into it", obstacle);
        }
        finally
        {
            Close(closed, false);
        }
    }

    /// <summary>Takes the right to list the folder from the account of the test, or gives it back.</summary>
    private static void Close(string folder, bool close) =>
        Deny(folder, close, UnixFileMode.None, OperatingSystem.IsWindows() ? FileSystemRights.ListDirectory : 0);

    /// <summary>The same for the right to make files in it.</summary>
    private static void WriteProtect(string folder, bool protect) =>
        Deny(folder, protect, UnixFileMode.UserRead | UnixFileMode.UserExecute, OperatingSystem.IsWindows() ? FileSystemRights.CreateFiles : 0);

    private static void Deny(string folder, bool close, UnixFileMode left, FileSystemRights denied)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, close ? left : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(identity.User!, denied, AccessControlType.Deny);
        if (close) security.AddAccessRule(rule); else security.RemoveAccessRule(rule);
        info.SetAccessControl(security);
    }

    /// <summary>One per test: it is deleted by itself at the end.</summary>
    private void MakeLink(string link, string target)
    {
        _link = link;
        if (OperatingSystem.IsWindows())
        {
            // A junction, which needs no administrator rights.
            using var mklink = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!;
            mklink.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }

    [Fact]
    public async Task ALink_IsNotFollowed()
    {
        Put(_chosen, Database, "a database");
        var other = Path.Combine(_root, "other");
        Put(other, "jellyfin_20260103_000000.db", "not deleted with the link");
        var link = Path.Combine(_current, "link");
        MakeLink(link, other);
        Assert.Single(Directory.GetFiles(link));

        Assert.Null(await LookAsync());
    }

    [Fact]
    public async Task TheAppsOwnUpdateService_AsksThisOne()
    {
        VelopackInit.Once();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
        services.AddControlMenuServices(_paths);
        services.AddSingleton(_config.Object); // instead of the one that reads the database
        using var provider = services.BuildServiceProvider();
        var updates = provider.GetRequiredService<IVelopackUpdateService>();
        // Nothing is downloaded here, so without backups it stops at that.
        Assert.IsNotType<UpdateRefusedException>(await Record.ExceptionAsync(() => updates.RequestApplyUpdateAsync()));

        Put(Path.Combine(_current, "MyBackups"), Database, "a database");

        await Assert.ThrowsAsync<UpdateRefusedException>(() => updates.RequestApplyUpdateAsync());
        Assert.False(provider.GetRequiredService<UpdateApplyState>().ApplyRequested);
    }
}
