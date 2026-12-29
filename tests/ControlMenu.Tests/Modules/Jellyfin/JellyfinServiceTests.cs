using System.Net;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using Moq;

namespace ControlMenu.Tests.Modules.Jellyfin;

public class JellyfinServiceTests
{
    private readonly Mock<ICommandExecutor> _mockExecutor = new();
    private readonly Mock<IConfigurationService> _mockConfig = new();
    private readonly Mock<IHttpClientFactory> _mockHttpFactory = new();
    private readonly Mock<IDependencyPathResolver> _mockResolver = new();
    private readonly Mock<IJellyfinDirectoryResolver> _mockDirectoryResolver = new();

    public JellyfinServiceTests()
    {
        _mockResolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string name, CancellationToken _) => name);
        _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync())
            .ReturnsAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
    }

    private JellyfinService CreateService() => new(_mockExecutor.Object, _mockConfig.Object, _mockHttpFactory.Object, _mockResolver.Object, _mockDirectoryResolver.Object);

    /// <summary>Matches a command given exactly these arguments, each one on its own.</summary>
    private static IReadOnlyList<string> Args(params string[] expected) =>
        It.Is<IReadOnlyList<string>>(actual => actual.SequenceEqual(expected));

    [Fact]
    public async Task GetContainerIdAsync_ParsesDockerPsOutput()
    {
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null))
            .ReturnsAsync("jellyfin");
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", Args("ps", "-a", "--filter", "name=^/jellyfin$", "--format", "{{.ID}}"), null, default))
            .ReturnsAsync(new CommandResult(0, "a1b2c3d4e5f6\n", "", false));

        var service = CreateService();
        var id = await service.GetContainerIdAsync();

        Assert.Equal("a1b2c3d4e5f6", id);
    }

    [Fact]
    public async Task GetContainerIdAsync_ReturnsNull_WhenNoContainer()
    {
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null))
            .ReturnsAsync("jellyfin");
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", Args("ps", "-a", "--filter", "name=^/jellyfin$", "--format", "{{.ID}}"), null, default))
            .ReturnsAsync(new CommandResult(0, "", "", false));

        var service = CreateService();
        var id = await service.GetContainerIdAsync();

        Assert.Null(id);
    }

    [Fact]
    public async Task GetContainerIdAsync_ReturnsNull_WhenDockerNamesMoreThanOneContainer()
    {
        // Whatever comes back is stopped next, so anything but exactly one is no answer.
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null)).ReturnsAsync("jellyfin");
        var two = new CommandResult(0, "a1b2c3d4e5f6\n0f0f0f0f0f0f\n", "", false);
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", It.IsAny<string>(), null, default)).ReturnsAsync(two);
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", It.IsAny<IReadOnlyList<string>>(), null, default)).ReturnsAsync(two);

        Assert.Null(await CreateService().GetContainerIdAsync());
    }

    [Fact]
    public async Task GetContainerIdAsync_MatchesADotInTheNameLiterally()
    {
        // docker reads the filter as a pattern, in which a bare dot stands for any character.
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null)).ReturnsAsync("jelly.fin");
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", Args("ps", "-a", "--filter", @"name=^/jelly\.fin$", "--format", "{{.ID}}"), null, default))
            .ReturnsAsync(new CommandResult(0, "a1b2c3d4e5f6\n", "", false));

        Assert.Equal("a1b2c3d4e5f6", await CreateService().GetContainerIdAsync());
    }

    [Theory]
    [InlineData("jellyfin # main media server")]
    [InlineData("x$ --all")]
    [InlineData("")]
    public async Task GetContainerIdAsync_NeverPassesDockerAStoredNameItWouldNotAccept(string stored)
    {
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null)).ReturnsAsync(stored);
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", It.IsAny<string>(), null, default))
            .ReturnsAsync(new CommandResult(0, "a1b2c3d4e5f6\n", "", false));

        Assert.Null(await CreateService().GetContainerIdAsync());
        Assert.Empty(_mockExecutor.Invocations);
    }

    private async Task<ComposeParseResult> ParseStoredComposeAsync(string configMount, string? containerName)
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var compose = Path.Combine(dir, "docker-compose.yml");
            await File.WriteAllTextAsync(compose,
                "services:\n  jellyfin:\n"
                + (containerName is null ? "" : $"    container_name: {containerName}\n")
                + $"    volumes:\n      - {(configMount == "valid" ? dir : configMount)}:/config\n");
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-compose-path", null)).ReturnsAsync(compose);
            return await CreateService().ParseComposeFileAsync();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ParseComposeFileAsync_ClearsTheOldContainerName_WhenTheFileHasNone()
    {
        // Kept, the name belongs to another compose file, and its container would be stopped.
        var result = await ParseStoredComposeAsync("valid", containerName: null);

        Assert.Null(result.ErrorMessage);
        _mockConfig.Verify(c => c.DeleteSettingAsync("jellyfin-container-name", null), Times.Once);
        _mockConfig.Verify(c => c.SetSettingAsync("jellyfin-db-path", result.DbPath!, null), Times.Once);
    }

    [Fact]
    public async Task ParseComposeFileAsync_ChangesNothing_WhenTheFileCannotBeUsed()
    {
        var result = await ParseStoredComposeAsync("./config", containerName: "other");

        Assert.NotNull(result.ErrorMessage);
        _mockConfig.Verify(c => c.SetSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        _mockConfig.Verify(c => c.DeleteSettingAsync(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task StopContainerAsync_StopsWithGracePeriod()
    {
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", Args("stop", "-t=15", "abc123"), null, default))
            .ReturnsAsync(new CommandResult(0, "abc123", "", false));

        var service = CreateService();
        var result = await service.StopContainerAsync("abc123");

        Assert.True(result);
    }

    [Fact]
    public async Task StartContainerAsync_StartsContainer()
    {
        _mockExecutor.Setup(e => e.ExecuteAsync("docker", Args("start", "abc123"), null, default))
            .ReturnsAsync(new CommandResult(0, "abc123", "", false));

        var service = CreateService();
        var result = await service.StartContainerAsync("abc123");

        Assert.True(result);
    }

    [Fact]
    public async Task BackupDatabaseAsync_IncludesWritesStillInTheWal()
    {
        // Jellyfin runs in WAL mode, and `docker stop -t=15` SIGKILLs a server that does not exit
        // in time, so the WAL can hold writes the main file lacks. The backup used File.Copy on the
        // main file alone and silently dropped them. Here the killed state is reproduced exactly:
        // db, -wal and -shm are copied aside while a writer still holds them uncheckpointed.
        var tempDir = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid().ToString("N"));
        var liveDir = Path.Combine(tempDir, "live");
        var killedDir = Path.Combine(tempDir, "killed");
        var backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(liveDir);
        Directory.CreateDirectory(killedDir);
        var livePath = Path.Combine(liveDir, "jellyfin.db");
        var killedPath = Path.Combine(killedDir, "jellyfin.db");

        try
        {
            using (var writer = OpenDb(livePath))
            {
                Exec(writer, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
                Exec(writer, "CREATE TABLE BaseItems (Name TEXT);");
                Exec(writer, "PRAGMA wal_checkpoint(TRUNCATE);");   // the table is in the main file
                Exec(writer, "INSERT INTO BaseItems VALUES ('in the wal');");

                foreach (var suffix in new[] { "", "-wal", "-shm" })
                    File.Copy(livePath + suffix, killedPath + suffix);
            }

            // Control: the main file alone really does lack the write, so this test can fail.
            var mainOnly = Path.Combine(tempDir, "main-only.db");
            File.Copy(killedPath, mainOnly);
            Assert.Equal(0, CountRows(mainOnly));

            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null)).ReturnsAsync(killedPath);
            _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(backupDir);

            var backupPath = await CreateService().BackupDatabaseAsync();

            Assert.NotNull(backupPath);
            Assert.Matches(@"jellyfin_\d{8}_\d{6}\.db$", backupPath);
            Assert.Equal(1, CountRows(backupPath!));
            // One self-contained file: retention globs *.db and would never prune a sidecar.
            Assert.Equal([Path.GetFileName(backupPath!)], Directory.GetFiles(backupDir).Select(Path.GetFileName));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BackupDatabaseAsync_ReturnsNullAndLeavesNoPartialFile_WhenTheSourceIsNotADatabase()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid().ToString("N"));
        var backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(tempDir);
        var sourceDbPath = Path.Combine(tempDir, "jellyfin.db");
        await File.WriteAllTextAsync(sourceDbPath, "this is not a sqlite database, just some bytes long enough to read");

        try
        {
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null)).ReturnsAsync(sourceDbPath);
            _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(backupDir);

            var backupPath = await CreateService().BackupDatabaseAsync();

            Assert.Null(backupPath);
            Assert.Empty(Directory.GetFiles(backupDir));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    /// <summary>Backups with the names of the next ten minutes, so that a new one finds its own
    /// name taken, as it does when two are made inside one second.</summary>
    private static Dictionary<string, string> TakeTheNextNames(string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        var now = DateTime.UtcNow;
        var taken = Enumerable.Range(0, 600)
            .ToDictionary(s => Path.Combine(backupDir, $"jellyfin_{now.AddSeconds(s):yyyyMMdd_HHmmss}.db"), s => $"backup {s}");
        foreach (var (path, text) in taken) File.WriteAllText(path, text);
        return taken;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BackupDatabaseAsync_NeverTouchesABackupThatHasItsName(bool sourceIsGood)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid().ToString("N"));
        var backupDir = Path.Combine(tempDir, "backups");
        var source = Path.Combine(tempDir, "jellyfin.db");
        var taken = TakeTheNextNames(backupDir);
        try
        {
            if (sourceIsGood)
            {
                using var conn = OpenDb(source);
                Exec(conn, "CREATE TABLE BaseItems (Id TEXT); INSERT INTO BaseItems VALUES ('a');");
            }
            else
            {
                File.WriteAllText(source, "this is not a sqlite database, just some bytes long enough to read");
            }
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null)).ReturnsAsync(source);
            _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(backupDir);

            var made = await CreateService().BackupDatabaseAsync();

            Assert.All(taken, t => Assert.Equal(t.Value, File.Exists(t.Key) ? File.ReadAllText(t.Key) : "gone"));
            Assert.Equal(sourceIsGood, made is not null);
            if (made is not null) Assert.Equal(1, CountRows(made));
            Assert.Equal(taken.Count + (sourceIsGood ? 1 : 0), DatabaseBackups.FindIn(backupDir).Count);
            Assert.Equal(DatabaseBackups.FindIn(backupDir).Count, Directory.GetFiles(backupDir).Length);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_ClearsWhatABrokenOffBackupLeft_AndNothingThatOnlyLooksLikeIt()
    {
        const string id = "0123456789abcdef0123456789abcdef";
        string[] kept =
        [
            $"jellyfin_20260111_000000.db",
            "jellyfin_20260111_000000.db.partial",       // no id: not ours
            $"library.db.{id}.partial",                  // another program's
            $"media-cards/Movies-20260101-000000.txt.{id}.partial",
        ];

        var left = await CleanUpAsync("5",
        [
            .. kept.Select(k => (k, 30)),
            ($"jellyfin_20260101_000000.db.{id}.partial", 30),
            ($"jellyfin_20260101_000000.db.{id}.partial-journal", 30),
            ($"media-cards/Movies-20260101-000000.png.{id}.partial", 30),
            ($"jellyfin_20260112_000000.db.{id}.partial", 0),   // may still be written
        ]);

        Assert.Equal([.. kept.Append($"jellyfin_20260112_000000.db.{id}.partial").Order(StringComparer.Ordinal)], left);
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_KeepsTheNewestByDate_BesideOneStampedInTheFuture()
    {
        // A clock that was wrong once stamps a backup 2030, and by name that stays the newest.
        var left = await CleanUpAsync("5",
            ("jellyfin_20300101_000000.db", 20), ("jellyfin_20260111_000000.db", 6), ("jellyfin_20260101_000000.db", 16));

        Assert.Equal(["jellyfin_20260111_000000.db", "jellyfin_20300101_000000.db"], left);
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_KeepsTheRealNewest_WhenTheWrongClockDatedTheFileAheadToo()
    {
        // A wrong clock stamps the name and the file alike. (A negative age is a date ahead.)
        var left = await CleanUpAsync("5",
            ("jellyfin_20300101_000000.db", -1000), ("jellyfin_20260111_000000.db", 6), ("jellyfin_20260101_000000.db", 16));

        Assert.Equal(["jellyfin_20260111_000000.db", "jellyfin_20300101_000000.db"], left);
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_DeletesNothing_WhenEveryFileIsDatedAhead()
    {
        string[] files = ["jellyfin_20300101_000000.db", "jellyfin_20300102_000000.db"];

        Assert.Equal(files, await CleanUpAsync("5", (files[0], -1000), (files[1], -1001)));
    }

    [Theory]
    [InlineData("999999")]
    [InlineData("2147483647")]
    [InlineData("99999999999")]
    public async Task CleanupOldBackupsAsync_DeletesNothing_WhenTheStoredRetentionIsBeyondAllDates(string stored)
    {
        string[] files = ["jellyfin_20260101_000000.db", "jellyfin_20260111_000000.db"];

        Assert.Equal(files, await CleanUpAsync(stored, (files[0], 20), (files[1], 10)));
    }

    [Fact]
    public async Task PreflightDateUpdateAsync_IsEmpty_WhenEverythingIsReady()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "jellyfin.db");
        File.WriteAllText(dbPath, "");
        try
        {
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null)).ReturnsAsync("jellyfin");
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null)).ReturnsAsync(dbPath);
            _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(Path.Combine(tempDir, "backups"));

            var problems = await CreateService().PreflightDateUpdateAsync();

            Assert.Empty(problems);
            Assert.Empty(Directory.GetFiles(Path.Combine(tempDir, "backups"), "*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("db-path-unset", "database path is not set")]
    [InlineData("db-file-missing", "database was not found")]
    [InlineData("sqlite3-missing", "sqlite3 is not installed")]
    [InlineData("sqlite3-foreign-file", "/cm/deps/sqlite3/version.dll belongs to another Windows account")]
    [InlineData("backup-dir-unwritable", "cannot be written")]
    public async Task PreflightDateUpdateAsync_NamesEachMissingPrecondition(string missing, string expected)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "jellyfin.db");
        File.WriteAllText(dbPath, "");
        var backupDir = Path.Combine(tempDir, "backups");
        try
        {
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-container-name", null)).ReturnsAsync("jellyfin");
            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null)).ReturnsAsync(missing switch
            {
                "db-path-unset" => null,
                "db-file-missing" => Path.Combine(tempDir, "nope.db"),
                _ => dbPath,
            });
            if (missing == "sqlite3-missing")
                _mockResolver.Setup(r => r.ResolveAsync("jellyfin", "sqlite3", It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new DependencyNotInstalledException("jellyfin", "sqlite3", "/cm/deps/sqlite3/sqlite3.exe"));
            if (missing == "sqlite3-foreign-file")
                _mockResolver.Setup(r => r.ResolveAsync("jellyfin", "sqlite3", It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new ForeignToolFileException("sqlite3", "/cm/deps/sqlite3/version.dll"));
            if (missing == "backup-dir-unwritable")
                File.WriteAllText(backupDir, "a file where the folder should be");
            _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(backupDir);

            var problems = await CreateService().PreflightDateUpdateAsync();

            var problem = Assert.Single(problems);
            Assert.Contains(expected, problem);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Microsoft.Data.Sqlite.SqliteConnection OpenDb(string path)
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        conn.Open();
        return conn;
    }

    private static void Exec(Microsoft.Data.Sqlite.SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long CountRows(string path)
    {
        using var conn = OpenDb(path);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM BaseItems";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task UpdateDateCreatedAsync_RunsSqlUpdate()
    {
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null))
            .ReturnsAsync("D:/DockerData/jellyfin/config/data/jellyfin.db");

        IReadOnlyList<string>? captured = null;
        _mockExecutor.Setup(e => e.ExecuteAsync("sqlite3",
                It.IsAny<IReadOnlyList<string>>(), null, It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<string>, string?, CancellationToken>((_, a, _, _) => captured = a)
            .ReturnsAsync(new CommandResult(0, "", "", false));

        var service = CreateService();
        var result = await service.UpdateDateCreatedAsync();

        Assert.True(result);
        // dbPath and the SQL statement are passed as discrete, un-concatenated arguments —
        // a dbPath containing a quote/space can no longer inject extra sqlite3 arguments.
        Assert.NotNull(captured);
        Assert.Equal("D:/DockerData/jellyfin/config/data/jellyfin.db", captured![0]);
        Assert.Contains("UPDATE BaseItems SET DateCreated=PremiereDate", captured[1]);
    }

    [Fact]
    public async Task UpdateDateCreatedAsync_RewritesOnlyEpisodesAndMovies()
    {
        // Unscoped, the statement also rewrote Person rows -- whose PremiereDate is a BIRTH date,
        // so actors acquired a 1976 "date added" -- plus Series, Seasons and BoxSets, scrambling the
        // Date Added sort for everything that is not an episode or a movie. The SQL is executed
        // here rather than string-matched, so a filter that parses but selects the wrong rows fails.
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null))
            .ReturnsAsync("D:/DockerData/jellyfin/config/data/jellyfin.db");

        IReadOnlyList<string>? captured = null;
        _mockExecutor.Setup(e => e.ExecuteAsync("sqlite3",
                It.IsAny<IReadOnlyList<string>>(), null, It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<string>, string?, CancellationToken>((_, a, _, _) => captured = a)
            .ReturnsAsync(new CommandResult(0, "", "", false));

        var service = CreateService();
        await service.UpdateDateCreatedAsync();
        Assert.NotNull(captured);

        using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        db.Open();
        using (var setup = db.CreateCommand())
        {
            setup.CommandText = """
                CREATE TABLE BaseItems (Type TEXT NOT NULL, DateCreated TEXT, PremiereDate TEXT);
                INSERT INTO BaseItems VALUES
                    ('MediaBrowser.Controller.Entities.TV.Episode',     '2026-09-01', '2011-04-17'),
                    ('MediaBrowser.Controller.Entities.Movies.Movie',   '2026-09-01', '1999-03-31'),
                    ('MediaBrowser.Controller.Entities.Person',         '2026-09-01', '1976-08-23'),
                    ('MediaBrowser.Controller.Entities.TV.Series',      '2026-09-01', '2011-04-17'),
                    ('MediaBrowser.Controller.Entities.TV.Season',      '2026-09-01', '2011-04-17'),
                    ('MediaBrowser.Controller.Entities.Movies.BoxSet',  '2026-09-01', '1999-03-31'),
                    ('MediaBrowser.Controller.Entities.TV.Episode',     '2026-09-01', NULL);
                """;
            setup.ExecuteNonQuery();
        }

        using (var update = db.CreateCommand())
        {
            update.CommandText = captured![1];
            update.ExecuteNonQuery();
        }

        var dateCreatedByType = new List<(string Type, string? DateCreated)>();
        using (var read = db.CreateCommand())
        {
            read.CommandText = "SELECT Type, DateCreated FROM BaseItems ORDER BY rowid";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                dateCreatedByType.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        Assert.Equal(
            [
                ("MediaBrowser.Controller.Entities.TV.Episode", "2011-04-17"),
                ("MediaBrowser.Controller.Entities.Movies.Movie", "1999-03-31"),
                ("MediaBrowser.Controller.Entities.Person", "2026-09-01"),
                ("MediaBrowser.Controller.Entities.TV.Series", "2026-09-01"),
                ("MediaBrowser.Controller.Entities.TV.Season", "2026-09-01"),
                ("MediaBrowser.Controller.Entities.Movies.BoxSet", "2026-09-01"),
                ("MediaBrowser.Controller.Entities.TV.Episode", "2026-09-01"),
            ],
            dateCreatedByType);
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_KeepsTheNewestThreeCardBackupsPerLibrary_RegardlessOfAge()
    {
        // Card backups live in media-cards/ and were invisible to retention, which globbed *.db
        // at the root -- several hundred KB per regeneration, accumulating forever. They are
        // pruned by count, never by age: the newest backup is the only route back from a bad
        // regeneration, and a library regenerated once a year must still have it.
        var backupDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var cardDir = Path.Combine(backupDir, "media-cards");
        _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(backupDir);
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-backup-retention-days", null)).ReturnsAsync("5");
        try
        {
            Directory.CreateDirectory(cardDir);
            // Five Movies backups, oldest first, every one older than the retention window.
            var movies = Enumerable.Range(1, 5)
                .Select(i => Path.Combine(cardDir, $"Movies-2026010{i}-000000.png")).ToArray();
            for (var i = 0; i < movies.Length; i++)
            {
                File.WriteAllText(movies[i], "png");
                File.SetLastWriteTimeUtc(movies[i], DateTime.UtcNow.AddDays(-30 + i));
            }
            // One lone TV Shows backup, far older still.
            var tv = Path.Combine(cardDir, "TV Shows-20250101-000000.png");
            File.WriteAllText(tv, "png");
            File.SetLastWriteTimeUtc(tv, DateTime.UtcNow.AddDays(-400));

            await CreateService().CleanupOldBackupsAsync();

            Assert.False(File.Exists(movies[0]));
            Assert.False(File.Exists(movies[1]));
            Assert.True(File.Exists(movies[2]));
            Assert.True(File.Exists(movies[3]));
            Assert.True(File.Exists(movies[4]));
            Assert.True(File.Exists(tv));   // the only backup its library has: kept, however old
        }
        finally
        {
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_RemovesOldFiles()
    {
        var backupDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync())
            .ReturnsAsync(backupDir);

        var oldFile = Path.Combine(backupDir, "jellyfin_20260101_000000.db");
        var newFile = Path.Combine(backupDir, "jellyfin_20260111_000000.db");
        try
        {
            Directory.CreateDirectory(backupDir);
            File.WriteAllText(oldFile, "old");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-10));
            File.WriteAllText(newFile, "new");

            _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-backup-retention-days", null))
                .ReturnsAsync("5");

            var service = CreateService();
            await service.CleanupOldBackupsAsync();

            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(newFile));
        }
        finally
        {
            if (File.Exists(oldFile)) File.Delete(oldFile);
            if (File.Exists(newFile)) File.Delete(newFile);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir);
        }
    }

    /// <summary>Runs the cleanup over a folder of files given as (name, age in days) and returns
    /// the names that are left, sorted.</summary>
    private async Task<string[]> CleanUpAsync(string retention, params (string Name, int AgeDays)[] files)
    {
        var backupDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _mockDirectoryResolver.Setup(r => r.GetBackupDirectoryAsync()).ReturnsAsync(backupDir);
        _mockConfig.Setup(c => c.GetSettingAsync("jellyfin-backup-retention-days", null)).ReturnsAsync(retention);
        try
        {
            foreach (var (name, ageDays) in files)
            {
                var path = Path.Combine(backupDir, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, name);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
            }

            await CreateService().CleanupOldBackupsAsync();

            return [.. Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(backupDir, f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal)];
        }
        finally
        {
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task CleanupOldBackupsAsync_DeletesNothing_WhenTheStoredRetentionIsBelowOneDay(string stored)
    {
        // Somebody who typed 0 may have meant "forever". A cutoff of now, or in the future, took
        // every backup, the one written seconds earlier in the same run included.
        string[] cards = [.. Enumerable.Range(1, 4).Select(i => $"media-cards/Movies-2026010{i}-000000.png")];

        var left = await CleanUpAsync(stored,
            [("jellyfin_20260101_000000.db", 20), ("jellyfin_20260111_000000.db", 0), .. cards.Select(c => (c, 9))]);

        Assert.Equal(["jellyfin_20260101_000000.db", "jellyfin_20260111_000000.db", .. cards], left);
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_KeepsTheNewestDatabaseBackup_HoweverOldItIs()
    {
        // The cleanup also runs after a card refresh, and after an update whose backup failed.
        // Neither adds a database backup, so going by age alone deleted the last one.
        var left = await CleanUpAsync("5",
            ("jellyfin_20260101_000000.db", 20), ("jellyfin_20260111_000000.db", 10));

        Assert.Equal(["jellyfin_20260111_000000.db"], left);
    }

    [Fact]
    public async Task CleanupOldBackupsAsync_LeavesDatabasesItDidNotWrite()
    {
        // The backup folder is the user's choice and may hold other databases, Jellyfin's own
        // jellyfin.db among them.
        string[] foreign = ["jellyfin.db", "jellyfin_20260101_000000 copy.db", "jellyfin_old.db", "library.db"];

        var left = await CleanUpAsync("5",
            [.. foreign.Select(f => (f, 30)), ("jellyfin_20260101_000000.db", 30), ("jellyfin_20260131_000000.db", 0)]);

        Assert.Equal([.. foreign.Append("jellyfin_20260131_000000.db").Order(StringComparer.Ordinal)], left);
    }

    [Fact]
    public async Task UpdateDateCreatedAsync_ResolvesViaDependencyPathResolver_NotBareName()
    {
        // Local-Dependencies-Only regression guard (mirrors AdbService_ResolvesViaDependencyPathResolver_NotBareName):
        // sqlite3 must be invoked at the resolved local path, never as a bare "sqlite3" off PATH.
        var localExecutor = new Mock<ICommandExecutor>();
        var localConfig = new Mock<IConfigurationService>();
        var localResolver = new Mock<IDependencyPathResolver>();
        var localDirectoryResolver = new Mock<IJellyfinDirectoryResolver>();

        localConfig.Setup(c => c.GetSettingAsync("jellyfin-db-path", null))
            .ReturnsAsync("D:/DockerData/jellyfin/config/data/jellyfin.db");
        localResolver.Setup(r => r.ResolveAsync("jellyfin", "sqlite3", It.IsAny<CancellationToken>()))
            .ReturnsAsync("/cm/local/sqlite3.exe");
        localExecutor.Setup(e => e.ExecuteAsync("/cm/local/sqlite3.exe",
                It.IsAny<IReadOnlyList<string>>(),
                null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommandResult(0, "", "", false));

        var service = new JellyfinService(localExecutor.Object, localConfig.Object,
            _mockHttpFactory.Object, localResolver.Object, localDirectoryResolver.Object);
        var result = await service.UpdateDateCreatedAsync();

        Assert.True(result);
        localExecutor.Verify(
            e => e.ExecuteAsync("sqlite3", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "JellyfinService must NOT call the executor with bare 'sqlite3' — local-deps rule.");
        localExecutor.Verify(
            e => e.ExecuteAsync("/cm/local/sqlite3.exe", It.IsAny<IReadOnlyList<string>>(), null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ---------------------------------------------------------------------
    // WaitForContainerReadyAsync -- readiness must not depend on `docker logs --since`
    // ---------------------------------------------------------------------
    //
    // Regression: readiness was decided by `docker logs --since <timestamp>` grepping for
    // "Startup complete". On a long-lived container that call silently returns ZERO lines for any
    // recent timestamp (verified: --since 2026-06-01 -> 467k lines, --since <today> -> 0), so the
    // check could never succeed even though Jellyfin logs "Main: Startup complete" ~14s after
    // start. Every step of the db-date-update routine succeeded and the run was still reported as
    // failed. Readiness now prefers the container's own healthcheck and falls back to a --tail read
    // whose timestamps are compared against the container start time.

    private void SetupStartedAt(string containerId, string startedAtIso) =>
        _mockExecutor.Setup(e => e.ExecuteAsync("docker",
                Args("inspect", "-f", "{{.State.StartedAt}}", containerId), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommandResult(0, startedAtIso + "\n", "", false));

    private void SetupHealth(string containerId, string status) =>
        _mockExecutor.Setup(e => e.ExecuteAsync("docker",
                Args("inspect", "-f", "{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}", containerId),
                null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommandResult(0, status + "\n", "", false));

    private void SetupLogs(string containerId, string stdout) =>
        _mockExecutor.Setup(e => e.ExecuteAsync("docker",
                Args("logs", "-t", "--tail", "200", containerId), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommandResult(0, stdout, "", false));

    [Fact]
    public void TheWaitForJellyfin_IsTheSameInBoth()
    {
        // The page calls the interface, so the interface's number is the one that counts.
        static object? Default(Type type) => type.GetMethod(nameof(IJellyfinService.WaitForContainerReadyAsync))!
            .GetParameters().Single(p => p.Name == "timeoutSeconds").DefaultValue;

        Assert.Equal(120, Default(typeof(IJellyfinService)));
        Assert.Equal(120, Default(typeof(JellyfinService)));
    }

    [Fact]
    public async Task WaitForContainerReadyAsync_ReturnsTrue_WhenTheContainerReportsHealthy()
    {
        SetupStartedAt("abc123", "2026-08-26T19:03:34.701211748Z");
        SetupHealth("abc123", "healthy");
        SetupLogs("abc123", "");   // no marker at all -- health alone must be enough

        Assert.True(await CreateService().WaitForContainerReadyAsync("abc123", timeoutSeconds: 0));
    }

    [Fact]
    public async Task WaitForContainerReadyAsync_ReturnsTrue_WhenNoHealthcheckButLogMarkerFollowsStart()
    {
        SetupStartedAt("abc123", "2026-08-26T19:03:34.701211748Z");
        SetupHealth("abc123", "none");   // image defines no healthcheck
        SetupLogs("abc123",
            "2026-08-26T19:03:48.778080977Z [15:03:48] [INF] [9] Main: Startup complete 0:00:13.5322133\n");

        Assert.True(await CreateService().WaitForContainerReadyAsync("abc123", timeoutSeconds: 0));
    }

    [Fact]
    public async Task WaitForContainerReadyAsync_IgnoresAStartupMarkerFromBeforeThisStart()
    {
        // The whole reason the original used --since: a long-lived container's log holds the
        // "Startup complete" line from every PREVIOUS start. Matching one of those would report
        // ready instantly while Jellyfin is still booting -- worse than the bug being fixed.
        SetupStartedAt("abc123", "2026-08-26T19:03:34.701211748Z");
        SetupHealth("abc123", "starting");
        SetupLogs("abc123",
            "2026-06-30T18:21:58.000000000Z [14:21:58] [INF] [9] Main: Startup complete 0:00:12.1\n");

        Assert.False(await CreateService().WaitForContainerReadyAsync("abc123", timeoutSeconds: 0));
    }

    [Fact]
    public async Task WaitForContainerReadyAsync_ReturnsFalse_WhenNeitherSignalArrivesBeforeTheDeadline()
    {
        SetupStartedAt("abc123", "2026-08-26T19:03:34.701211748Z");
        SetupHealth("abc123", "starting");
        SetupLogs("abc123", "2026-08-26T19:03:40.000000000Z [15:03:40] [INF] Loading plugins\n");

        Assert.False(await CreateService().WaitForContainerReadyAsync("abc123", timeoutSeconds: 0));
    }

    [Fact]
    public async Task WaitForContainerReadyAsync_NeverUsesDockerLogsSince()
    {
        // --since is the broken primitive. Pin it out so it cannot creep back in.
        SetupStartedAt("abc123", "2026-08-26T19:03:34.701211748Z");
        SetupHealth("abc123", "healthy");
        SetupLogs("abc123", "");

        await CreateService().WaitForContainerReadyAsync("abc123", timeoutSeconds: 0);

        _mockExecutor.Verify(e => e.ExecuteAsync("docker",
            It.Is<IReadOnlyList<string>>(a => a.Any(arg => arg.Contains("--since"))), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "readiness must not depend on `docker logs --since` -- it returns nothing on long-lived containers");
    }

    private (JellyfinService Service, List<HttpRequestMessage> Requests) CreateServiceCapturingHttp(HttpStatusCode answer = HttpStatusCode.NoContent)
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new ScriptedHandler(requests.Add, _ => new HttpResponseMessage(answer));
        _mockHttpFactory.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(handler, disposeHandler: false));
        return (CreateService(), requests);
    }

    [Fact]
    public async Task TriggerPersonImageDownloadAsync_PostsToTheRefreshEndpoint()
    {
        var (service, requests) = CreateServiceCapturingHttp();

        await service.TriggerPersonImageDownloadAsync(
            "abc-123", new JellyfinApiConfig("http://jf:8096", "key", "user-1"));

        var req = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        var uri = req.RequestUri!.ToString();
        Assert.Contains("/Items/abc-123/Refresh", uri);
        Assert.Contains("imageRefreshMode=FullRefresh", uri);
        Assert.Contains("replaceAllImages=false", uri);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ARefusedImageRequest_Throws(HttpStatusCode answer)
    {
        var (service, _) = CreateServiceCapturingHttp(answer);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => service.TriggerPersonImageDownloadAsync(
            "abc-123", new JellyfinApiConfig("http://jf:8096", "key", "user-1")));

        Assert.Equal(answer, error.StatusCode);
    }

    [Fact]
    public async Task TriggerPersonImageDownloadAsync_NeverJustReadsTheItem()
    {
        // The original implementation GET-ed /Users/{userId}/Items/{personId}. That only reads the
        // item -- no metadata provider is ever contacted -- so the job reported success while
        // downloading nothing. Pin the regression out.
        var (service, requests) = CreateServiceCapturingHttp();

        await service.TriggerPersonImageDownloadAsync(
            "abc-123", new JellyfinApiConfig("http://jf:8096", "key", "user-1"));

        Assert.DoesNotContain(requests, r => r.Method == HttpMethod.Get);
        Assert.DoesNotContain(requests, r => r.RequestUri!.ToString().Contains("/Users/"));
    }

    [Fact]
    public async Task TriggerPersonImageDownloadAsync_StillRefreshes_WhenUserIdIsNotConfigured()
    {
        // Refresh is not user-scoped. The old UserId null-guard silently turned the whole job into
        // a no-op whenever jellyfin-user-id was unset.
        var (service, requests) = CreateServiceCapturingHttp();

        await service.TriggerPersonImageDownloadAsync(
            "abc-123", new JellyfinApiConfig("http://jf:8096", "key", null));

        var req = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Contains("/Items/abc-123/Refresh", req.RequestUri!.ToString());
    }
}
