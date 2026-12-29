using ControlMenu.Data;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Tests.Data;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlMenu.Tests.Modules.Cameras;

public class CameraServiceTests : IDisposable
{
    private readonly InMemoryDbContextFactory _dbFactory;
    private readonly Mock<IConfigurationService> _config = new();
    private readonly Mock<ICameraChangeNotifier> _notifier = new();
    private readonly FakeTimeProvider _time = new();
    private readonly CameraService _sut;

    public CameraServiceTests()
    {
        _dbFactory = TestDbContextFactory.CreateFactory();
        _sut = new CameraService(_dbFactory, _config.Object, _notifier.Object, _time);
    }

    public void Dispose() => _dbFactory.Dispose();

    private static Camera NewCamera(string name = "Test", string ip = "192.168.1.50") => new()
    {
        Name = name, IpAddress = ip, Port = 554, IsOnvif = true, Enabled = true,
    };

    [Fact]
    public async Task AddAsync_AssignsId_PersistsRow_StoresCredentials_NotifiesChange()
    {
        var saved = await _sut.AddAsync(NewCamera(), "admin", "secret");

        Assert.NotEqual(Guid.Empty, saved.Id);
        var fetched = await _sut.GetAsync(saved.Id);
        Assert.NotNull(fetched);
        Assert.Equal("Test", fetched.Name);
        _config.Verify(c => c.SetSecretAsync($"camera-{saved.Id:N}-username", "admin", "cameras"), Times.Once);
        _config.Verify(c => c.SetSecretAsync($"camera-{saved.Id:N}-password", "secret", "cameras"), Times.Once);
        _notifier.Verify(n => n.NotifyChanged(), Times.Once);
    }

    [Fact]
    public async Task GetEnabledAsync_FiltersDisabled()
    {
        var enabled = NewCamera("Enabled");
        var disabled = NewCamera("Disabled", "192.168.1.51");
        disabled.Enabled = false;
        await _sut.AddAsync(enabled, "u", "p");
        await _sut.AddAsync(disabled, "u", "p");

        var result = await _sut.GetEnabledAsync();
        Assert.Single(result);
        Assert.Equal("Enabled", result[0].Name);
    }

    [Fact]
    public async Task DeleteAsync_RemovesRow_RemovesSecrets_NotifiesChange()
    {
        var saved = await _sut.AddAsync(NewCamera(), "u", "p");
        _notifier.Reset();

        await _sut.DeleteAsync(saved.Id);

        Assert.Null(await _sut.GetAsync(saved.Id));
        _config.Verify(c => c.DeleteSettingAsync($"camera-{saved.Id:N}-username", "cameras"), Times.Once);
        _config.Verify(c => c.DeleteSettingAsync($"camera-{saved.Id:N}-password", "cameras"), Times.Once);
        _notifier.Verify(n => n.NotifyChanged(), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_PersistsChanges_NotifiesChange()
    {
        var saved = await _sut.AddAsync(NewCamera(), "u", "p");
        _notifier.Reset();

        saved.Name = "Renamed";
        saved.Enabled = false;
        await _sut.UpdateAsync(saved);

        var fetched = await _sut.GetAsync(saved.Id);
        Assert.Equal("Renamed", fetched!.Name);
        Assert.False(fetched.Enabled);
        _notifier.Verify(n => n.NotifyChanged(), Times.Once);
    }

    [Theory]
    [InlineData("rtsp://10.0.0.5:554/a/b?c=1&d=2", "rtsp://10.0.0.5:8554/a/b?c=1&d=2")]
    [InlineData("rtsp://10.0.0.5/a/b?t=10:30", "rtsp://10.0.0.5:8554/a/b?t=10:30")]
    [InlineData("rtsps://10.0.0.5:322/live", "rtsps://10.0.0.5:8554/live")]
    [InlineData("rtsp://10.0.0.5", "rtsp://10.0.0.5:8554")]
    [InlineData("rtsp://[fd00::5]:554/live", "rtsp://[fd00::5]:8554/live")]
    [InlineData("rtsp://u:p@10.0.0.5:554/live", "rtsp://u:p@10.0.0.5:8554/live")]
    [InlineData(null, null)]
    public async Task AChangedPort_GoesIntoTheStreamAddress(string? before, string? after)
    {
        var camera = NewCamera();
        camera.RtspStreamUrl = before;
        var id = (await _sut.AddAsync(camera, "u", "p")).Id;
        var changed = (await _sut.GetAsync(id))!;
        changed.Port = 8554;

        await _sut.UpdateAsync(changed);

        var stored = (await _sut.GetAsync(id))!;
        Assert.Equal((8554, after), (stored.Port, stored.RtspStreamUrl));
    }

    /// <summary>The list can show another port than the one the stream comes from.</summary>
    [Fact]
    public async Task AnUnchangedPort_LeavesTheStreamAlone()
    {
        var camera = NewCamera();
        camera.RtspStreamUrl = "rtsp://10.0.0.5:8554/live";
        var id = (await _sut.AddAsync(camera, "u", "p")).Id;
        var changed = (await _sut.GetAsync(id))!;
        changed.Name = "Garden";

        await _sut.UpdateAsync(changed);

        var stored = (await _sut.GetAsync(id))!;
        Assert.Equal(("Garden", 554, "rtsp://10.0.0.5:8554/live"), (stored.Name, stored.Port, stored.RtspStreamUrl));
    }

    [Fact]
    public async Task SetCredentialsAsync_NotifiesOnce_AfterBothSecretsAreStored()
    {
        // go2rtc's config is rebuilt on this notification, so it must not come before the password.
        var id = Guid.NewGuid();
        var calls = new List<string>();
        _config.Setup(c => c.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), "cameras"))
            .Callback((string key, string _, string? _) => calls.Add(key))
            .Returns(Task.CompletedTask);
        _notifier.Setup(n => n.NotifyChanged()).Callback(() => calls.Add("notify"));

        await _sut.SetCredentialsAsync(id, "admin", "new");

        Assert.Equal([$"camera-{id:N}-username", $"camera-{id:N}-password", "notify"], calls);
    }

    /// <summary>Two encrypted empty texts would count as unreadable under another account.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEmptyLogin_IsNotStored_AndTheOldOneGoes(bool add)
    {
        var id = Guid.NewGuid();
        var camera = NewCamera();
        camera.Id = id;

        if (add) await _sut.AddAsync(camera, "", "");
        else await _sut.SetCredentialsAsync(id, "", "");

        _config.Verify(c => c.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        _config.Verify(c => c.DeleteSettingAsync($"camera-{id:N}-username", "cameras"), Times.Once);
        _config.Verify(c => c.DeleteSettingAsync($"camera-{id:N}-password", "cameras"), Times.Once);
        _notifier.Verify(n => n.NotifyChanged(), Times.Once);
    }

    [Fact]
    public async Task UpdateLastSeenAsync_BumpsTimestamp()
    {
        var saved = await _sut.AddAsync(NewCamera(), "u", "p");
        var seededTimestamp = saved.LastSeen;
        Assert.NotNull(seededTimestamp);

        // Move the clock rather than sleeping: a real 10ms sleep is not guaranteed to advance
        // DateTime.UtcNow at all, whose resolution on Windows is ~15.6ms.
        _time.Advance(TimeSpan.FromSeconds(1));
        await _sut.UpdateLastSeenAsync(saved.Id);

        var fetched = await _sut.GetAsync(saved.Id);
        Assert.NotNull(fetched!.LastSeen);
        Assert.True(fetched.LastSeen > seededTimestamp);
    }

    [Fact]
    public async Task GetCredentialsAsync_ReturnsNull_WhenAnyMissing()
    {
        var id = Guid.NewGuid();
        _config.Setup(c => c.GetSecretAsync($"camera-{id:N}-username", "cameras")).ReturnsAsync("admin");
        _config.Setup(c => c.GetSecretAsync($"camera-{id:N}-password", "cameras")).ReturnsAsync((string?)null);

        var result = await _sut.GetCredentialsAsync(id);
        Assert.Null(result);
    }

    [Fact]
    public async Task GetCredentialsAsync_ReturnsTuple_WhenBothPresent()
    {
        var id = Guid.NewGuid();
        _config.Setup(c => c.GetSecretAsync($"camera-{id:N}-username", "cameras")).ReturnsAsync("admin");
        _config.Setup(c => c.GetSecretAsync($"camera-{id:N}-password", "cameras")).ReturnsAsync("secret");

        var result = await _sut.GetCredentialsAsync(id);
        Assert.NotNull(result);
        Assert.Equal("admin", result.Value.Username);
        Assert.Equal("secret", result.Value.Password);
    }

    [Fact]
    public async Task DeleteAllAsync_RemovesAllRows_RemovesSecrets_NotifiesOnce()
    {
        await _sut.AddAsync(NewCamera("A", "192.168.1.50"), "u1", "p1");
        await _sut.AddAsync(NewCamera("B", "192.168.1.51"), "u2", "p2");
        _notifier.Reset();

        var deleted = await _sut.DeleteAllAsync();

        Assert.Equal(2, deleted);
        Assert.Empty(await _sut.GetAllAsync());
        _config.Verify(c => c.DeleteSettingAsync(It.Is<string>(s => s.StartsWith("camera-")), "cameras"),
            Times.Exactly(4)); // 2 cameras x (username + password)
        _notifier.Verify(n => n.NotifyChanged(), Times.Once);
    }

    [Fact]
    public async Task DeleteAllAsync_ReturnsZero_WhenEmpty()
    {
        var deleted = await _sut.DeleteAllAsync();
        Assert.Equal(0, deleted);
        _notifier.Verify(n => n.NotifyChanged(), Times.Never);
    }
}
