using ControlMenu.Data;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Services;

/// <summary>
/// The data has a new owner: another Windows account opens the database, but not the keys of the one
/// before. The two accounts here have real key rings in one folder.
/// </summary>
public sealed class UnreadableSecretTests : IDisposable
{
    private readonly string _keys = Path.Combine(Path.GetTempPath(), "cm-keys-" + Guid.NewGuid().ToString("N"));
    private readonly InMemoryDbContextFactory _dbFactory = TestDbContextFactory.CreateFactory();
    private readonly KeyRingAccount _before;
    private readonly KeyRingAccount _now;
    private readonly ListLogger _log = new();

    public UnreadableSecretTests()
    {
        Directory.CreateDirectory(_keys);
        _before = new KeyRingAccount(_keys);
        _now = new KeyRingAccount(_keys);
    }

    public void Dispose()
    {
        _before.Dispose();
        _now.Dispose();
        _dbFactory.Dispose();
        Directory.Delete(_keys, recursive: true);
    }

    private ConfigurationService Start(KeyRingAccount account) => new(_dbFactory, account.Start(), _log);

    private string Stored(string key)
    {
        using var db = _dbFactory.CreateDbContext();
        return db.Settings.Single(s => s.Key == key).Value;
    }

    [Fact]
    public async Task ASecretOfAnotherAccount_CountsAsNotThere_AndStaysAsItIs()
    {
        var before = Start(_before);
        await before.SetSecretAsync("smtp-password", "hunter2");
        await before.SetSettingAsync("smtp-server", "mail.example.com");
        var stored = Stored("smtp-password");

        var now = Start(_now);

        Assert.Null(await now.GetSecretAsync("smtp-password"));
        Assert.True(await now.IsSecretUnreadableAsync("smtp-password"));
        Assert.Equal("mail.example.com", await now.GetSettingAsync("smtp-server"));
        Assert.Equal(stored, Stored("smtp-password"));
    }

    [Fact]
    public async Task TheLogNamesTheSettingOnce_AndNeverItsContent()
    {
        await Start(_before).SetSecretAsync("smtp-password", "hunter2");
        var now = Start(_now);

        // Every circuit has a service of its own, and the cameras are read again every few minutes.
        await now.GetSecretAsync("smtp-password");
        await now.IsSecretUnreadableAsync("smtp-password");
        await Start(_now).GetSecretAsync("smtp-password");

        var line = Assert.Single(_log.Lines);
        Assert.Contains("smtp-password", line);
        Assert.DoesNotContain(Stored("smtp-password"), line);
        Assert.DoesNotContain("hunter2", line);
    }

    [Fact]
    public async Task ANewSecret_IsSavedAndReadAgain_AlsoAfterTheNextStart()
    {
        await Start(_before).SetSecretAsync("smtp-password", "hunter2");
        var now = Start(_now);
        Assert.Null(await now.GetSecretAsync("smtp-password"));

        await now.SetSecretAsync("smtp-password", "correct horse");

        Assert.Equal("correct horse", await now.GetSecretAsync("smtp-password"));
        Assert.False(await now.IsSecretUnreadableAsync("smtp-password"));
        Assert.Equal("correct horse", await Start(_now).GetSecretAsync("smtp-password"));
    }

    [Fact]
    public async Task TheAccountBefore_StillReadsItsOwn_WhenAnotherOneHasSavedSomethingElse()
    {
        await Start(_before).SetSecretAsync("smtp-password", "hunter2");
        await Start(_now).SetSecretAsync("jellyfin-api-key", "abc");

        var before = Start(_before);

        Assert.Equal("hunter2", await before.GetSecretAsync("smtp-password"));
        await before.SetSecretAsync("smtp-password", "hunter3");
        Assert.Equal("hunter3", await Start(_before).GetSecretAsync("smtp-password"));
    }

    [Fact]
    public async Task OnlyASecretThatIsThereAndCannotBeRead_IsUnreadable()
    {
        var service = Start(_now);
        await service.SetSecretAsync("smtp-password", "hunter2");
        await service.SetSettingAsync("smtp-server", "mail.example.com");

        Assert.False(await service.IsSecretUnreadableAsync("smtp-password"));
        Assert.False(await service.IsSecretUnreadableAsync("smtp-server"));
        Assert.False(await service.IsSecretUnreadableAsync("nothing-saved"));
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task AnotherError_IsNotTakenForAnUnreadableSecret()
    {
        var store = new Mock<ISecretStore>();
        store.Setup(s => s.Encrypt(It.IsAny<string>())).Returns("x");
        store.Setup(s => s.Decrypt("x")).Throws(new IOException("the disk is gone"));
        var service = new ConfigurationService(_dbFactory, store.Object, NullLogger<ConfigurationService>.Instance);
        await service.SetSecretAsync("smtp-password", "hunter2");

        await Assert.ThrowsAsync<IOException>(() => service.GetSecretAsync("smtp-password"));
        await Assert.ThrowsAsync<IOException>(() => service.IsSecretUnreadableAsync("smtp-password"));
    }

    [Fact]
    public async Task ACameraOfAnotherAccount_HasNoLogin_UntilItIsEnteredAgain()
    {
        CameraService Cameras(KeyRingAccount account) =>
            new(_dbFactory, Start(account), Mock.Of<ICameraChangeNotifier>(), TimeProvider.System);
        var before = Cameras(_before);
        var porch = await before.AddAsync(new Camera { Name = "Porch", IpAddress = "192.168.1.10" }, "admin", "secret");
        var yard = await before.AddAsync(new Camera { Name = "Yard", IpAddress = "192.168.1.11" }, "admin", "secret");

        var now = Cameras(_now);

        Assert.Null(await now.GetCredentialsAsync(porch.Id));
        Assert.True(await now.IsLoginUnreadableAsync(porch.Id));

        await now.SetCredentialsAsync(porch.Id, "admin", "new");

        Assert.Equal(("admin", "new"), await now.GetCredentialsAsync(porch.Id));
        Assert.False(await now.IsLoginUnreadableAsync(porch.Id));
        Assert.True(await now.IsLoginUnreadableAsync(yard.Id));
    }

    private sealed class ListLogger : ILogger<ConfigurationService>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }
}
