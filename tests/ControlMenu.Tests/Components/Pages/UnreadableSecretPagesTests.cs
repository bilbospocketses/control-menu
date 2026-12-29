using Bunit;
using ControlMenu.Common.Update;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Data.Entities;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Services.Update;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.TestHelpers;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>
/// A saved password that this Windows account cannot read: each page that has a field for it says so,
/// and what was not typed again is neither overwritten nor deleted. The same holds for a secret that a
/// second page changed while the first one was open.
/// </summary>
public sealed class UnreadableSecretPagesTests : BunitContext
{
    private const string Sentence = "cannot be read by this Windows account. Enter it again";

    private readonly Mock<IConfigurationService> _config = new();
    private readonly Mock<ICameraService> _cameras = new();

    public UnreadableSecretPagesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_config.Object);
        Services.AddSingleton(Mock.Of<IEmailService>());
        Services.AddSingleton(_cameras.Object);
    }

    private void Unreadable(string key) => _config.Setup(c => c.IsSecretUnreadableAsync(key, null)).ReturnsAsync(true);

    private void NothingHappenedTo(string key)
    {
        _config.Verify(c => c.SetSecretAsync(key, It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        _config.Verify(c => c.SetSettingAsync(key, It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        _config.Verify(c => c.DeleteSettingAsync(key, It.IsAny<string?>()), Times.Never);
    }

    /// <summary>One saved secret, as the pages find it. "Behind the page" is a write to <see cref="Saved.Value"/>.</summary>
    private sealed class Saved { public string? Value; }

    private Saved Save(string key, string? value)
    {
        var saved = new Saved { Value = value };
        _config.Setup(c => c.GetSecretAsync(key, null)).ReturnsAsync(() => saved.Value);
        _config.Setup(c => c.SetSecretAsync(key, It.IsAny<string>(), null))
            .Callback((string _, string v, string? _) => saved.Value = v).Returns(Task.CompletedTask);
        _config.Setup(c => c.DeleteSettingAsync(key, null)).Callback(() => saved.Value = null).Returns(Task.CompletedTask);
        return saved;
    }

    private IRenderedComponent<GeneralSettings> RenderGeneral()
    {
        Services.AddSingleton(Mock.Of<IVelopackUpdateService>());
        Services.AddSingleton(new AppUpdateResult(
            UpdateNoteFile.In(Path.Combine(Path.GetTempPath(), "cm-none-" + Guid.NewGuid().ToString("N"))),
            () => "1.3.2", NullLogger<AppUpdateResult>.Instance));
        return Render<GeneralSettings>();
    }

    private IRenderedComponent<JellyfinSettingsSection> RenderJellyfin()
    {
        var folders = new Mock<IJellyfinDirectoryResolver>();
        folders.Setup(d => d.GetBackupDirectoryAsync()).ReturnsAsync(Path.Combine(Path.GetTempPath(), "cm-none", "Backups"));
        folders.Setup(d => d.GetLogDirectoryAsync()).ReturnsAsync(Path.Combine(Path.GetTempPath(), "cm-none", "Logs"));
        folders.Setup(d => d.GetBackupStats(It.IsAny<string>())).Returns(new BackupDirectoryStats(0, 0));
        Services.AddSingleton(folders.Object);
        Services.AddSingleton(Mock.Of<IJellyfinService>());
        return Render<JellyfinSettingsSection>();
    }

    [Fact]
    public void General_SaysIt_KeepsIt_AndTakesANewOne()
    {
        Unreadable("smtp-password");
        var page = RenderGeneral();
        Assert.Contains($"The saved password {Sentence}", page.Markup);

        page.Find("input[placeholder='mail.smtp2go.com']").Change("mail.example.com");

        NothingHappenedTo("smtp-password");

        page.Find("input[type=password]").Change("new");

        _config.Verify(c => c.SetSecretAsync("smtp-password", "new", null), Times.Once);
        Assert.DoesNotContain(Sentence, page.Markup);
    }

    [Fact]
    public void Jellyfin_SaysIt_KeepsIt_AndTakesANewOne()
    {
        Unreadable("jellyfin-api-key");
        var page = RenderJellyfin();
        Assert.Contains($"The saved API key {Sentence}", page.Markup);

        page.Find("input[placeholder='http://127.0.0.1:8096']").Change("http://127.0.0.1:8097");

        NothingHappenedTo("jellyfin-api-key");

        page.Find("input[type=password]").Change("new");

        _config.Verify(c => c.SetSecretAsync("jellyfin-api-key", "new", null), Times.Once);
        Assert.DoesNotContain(Sentence, page.Markup);
    }

    [Fact]
    public async Task TheWizard_SaysIt_AndKeepsIt()
    {
        Unreadable("smtp-password");
        Unreadable("jellyfin-api-key");
        var state = new SetupWizard.WizardState();

        var email = Render<WizardEmail>(p => p.Add(c => c.State, state));
        var jellyfin = Render<WizardJellyfin>(p => p.Add(c => c.State, state));
        Assert.Contains($"The saved password {Sentence}", email.Markup);
        Assert.Contains($"The saved API key {Sentence}", jellyfin.Markup);

        await email.InvokeAsync(email.Instance.SaveAsync);
        await jellyfin.InvokeAsync(jellyfin.Instance.SaveAsync);

        NothingHappenedTo("smtp-password");
        NothingHappenedTo("jellyfin-api-key");
    }

    [Fact]
    public async Task TheWizardsPassword_IsSavedOnlyIfItWasChangedThere()
    {
        var saved = Save("smtp-password", "old");
        var page = Render<WizardEmail>(p => p.Add(c => c.State, new SetupWizard.WizardState()));
        saved.Value = "from another page";

        await page.InvokeAsync(page.Instance.SaveAsync);
        Assert.Equal("from another page", saved.Value);

        page.Find("input[type=password]").Change("typed here");
        await page.InvokeAsync(page.Instance.SaveAsync);
        Assert.Equal("typed here", saved.Value);

        saved.Value = "from another page";
        await page.InvokeAsync(page.Instance.SaveAsync); // what this page has saved is not a change any more
        Assert.Equal("from another page", saved.Value);
    }

    [Fact]
    public async Task TheWizardsApiKey_IsSavedOnlyIfItWasChangedThere()
    {
        var saved = Save("jellyfin-api-key", "old");
        var page = Render<WizardJellyfin>(p => p.Add(c => c.State, new SetupWizard.WizardState()));
        saved.Value = "from another page";

        await page.InvokeAsync(page.Instance.SaveAsync);
        Assert.Equal("from another page", saved.Value);

        page.Find("input[type=password]").Change("typed here");
        await page.InvokeAsync(page.Instance.SaveAsync);
        Assert.Equal("typed here", saved.Value);

        saved.Value = "from another page";
        await page.InvokeAsync(page.Instance.SaveAsync);
        Assert.Equal("from another page", saved.Value);
    }

    [Fact]
    public void WithoutSuchASecret_GeneralSaysNothing() => Assert.DoesNotContain(Sentence, RenderGeneral().Markup);

    [Fact]
    public void WithoutSuchASecret_JellyfinSaysNothing() => Assert.DoesNotContain(Sentence, RenderJellyfin().Markup);

    private IRenderedComponent<DeviceManagement> RenderDevices(Device device) =>
        RenderDevices(Mock.Of<IDeviceService>(d => d.GetAllDevicesAsync() == Task.FromResult<IReadOnlyList<Device>>(new[] { device })));

    private IRenderedComponent<DeviceManagement> RenderDevices(IDeviceService devices)
    {
        var scans = new Mock<IScanLifecycleHandler>();
        scans.Setup(h => h.Discovered).Returns([]);
        Services.AddSingleton(devices);
        Services.AddSingleton(Mock.Of<IDeviceChangeNotifier>());
        Services.AddSingleton(Mock.Of<IDeviceQuickScanService>());
        Services.AddSingleton(scans.Object);
        Services.AddSingleton(Mock.Of<IDeviceRegistrationService>());
        Services.AddSingleton(new IntervalChangeSignal());
        return Render<DeviceManagement>();
    }

    private static void Click(IRenderedComponent<DeviceManagement> page, string text) =>
        page.FindAll("button").Single(b => b.TextContent.Trim() == text).Click();

    /// <summary>The mark in the column "PIN?" of the row with this name.</summary>
    private static bool ShowsAPin(IRenderedComponent<DeviceManagement> page, string name) =>
        page.FindAll("tbody tr").Single(r => r.Children[1].TextContent == name).QuerySelector("[title='PIN is set']") is not null;

    private static Device Phone() =>
        new() { Id = Guid.NewGuid(), Name = "Phone", MacAddress = "aa-bb-cc-dd-ee-ff", ModuleId = "android-devices" };

    [Fact]
    public void ADevicesPin_ThatCannotBeRead_IsNotDeletedByTheEmptyField()
    {
        var device = Phone();
        var key = $"device-pin-{device.Id}";
        Unreadable(key);
        var page = RenderDevices(device);

        Click(page, "Edit");
        Assert.Contains($"The saved PIN {Sentence}", page.Markup);
        Click(page, "Save Changes");

        NothingHappenedTo(key);
    }

    [Theory]
    [InlineData("1111", "", null)]       // cleared by the person: deleted
    [InlineData("1111", "3333", "3333")]
    [InlineData(null, "3333", "3333")]
    [InlineData("1111", null, "2222")]   // not touched: what another page saved in between stays
    [InlineData(null, null, "2222")]
    public void ADevicesPin_IsSavedOrDeletedOnlyIfItWasChangedThere(string? atOpening, string? typed, string? after)
    {
        var device = Phone();
        var saved = Save($"device-pin-{device.Id}", atOpening);
        var page = RenderDevices(device);

        Click(page, "Edit");
        Assert.DoesNotContain(Sentence, page.Markup);
        saved.Value = "2222";
        page.Find("input[placeholder='Living Room TV']").Change("Another name");
        if (typed is not null) page.Find("input[type=password]").Input(typed);
        Click(page, "Save Changes");

        Assert.Equal(after, saved.Value);
        Assert.Equal(after is not null, ShowsAPin(page, "Phone"));
    }

    [Theory]
    [InlineData("11-22-33-44-55-66")]
    [InlineData("aa-bb-cc-dd-ee-ff")] // the MAC of a device that is there already, and stands first in the list
    public async Task ANewDevicesPin_IsSavedForThatDevice(string mac)
    {
        using var db = TestDbContextFactory.CreateFactory();
        var devices = new DeviceService(db, Mock.Of<IDeviceChangeNotifier>(), TimeProvider.System);
        await devices.AddDeviceAsync(Phone());
        var written = new List<(string, string)>();
        _config.Setup(c => c.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), null))
            .Callback((string key, string pin, string? _) => written.Add((key, pin))).Returns(Task.CompletedTask);
        _config.Setup(c => c.GetSecretAsync(It.IsAny<string>(), null))
            .ReturnsAsync((string key, string? _) => written.Where(w => w.Item1 == key).Select(w => w.Item2).LastOrDefault());
        var page = RenderDevices(devices);
        page.WaitForAssertionOrHung(() => Assert.Contains("Phone", page.Markup));

        Click(page, "Add Device Manually");
        page.Find("input[placeholder='Living Room TV']").Change("Tablet");
        page.Find("input[placeholder='aa-bb-cc-dd-ee-ff']").Change(mac);
        page.Find("input[type=password]").Input("2222");
        Click(page, "Add Device");
        page.WaitForAssertionOrHung(() => Assert.Contains("Device added successfully.", page.Markup));

        var added = (await devices.GetAllDevicesAsync()).Single(d => d.Name == "Tablet");
        Assert.Equal([($"device-pin-{added.Id}", "2222")], written);
        Assert.True(ShowsAPin(page, "Tablet"));
        Assert.False(ShowsAPin(page, "Phone"));
    }

    [Fact]
    public async Task ANewDevice_WhosePinCannotBeSaved_IsInTheListWithoutTheMark()
    {
        using var db = TestDbContextFactory.CreateFactory();
        var devices = new DeviceService(db, Mock.Of<IDeviceChangeNotifier>(), TimeProvider.System);
        await devices.AddDeviceAsync(Phone());
        _config.Setup(c => c.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), null))
            .ThrowsAsync(new InvalidOperationException("the database is locked"));
        var page = RenderDevices(devices);
        page.WaitForAssertionOrHung(() => Assert.Contains("Phone", page.Markup));

        Click(page, "Add Device Manually");
        page.Find("input[placeholder='Living Room TV']").Change("Tablet");
        page.Find("input[placeholder='aa-bb-cc-dd-ee-ff']").Change("11-22-33-44-55-66");
        page.Find("input[type=password]").Input("2222");
        Click(page, "Add Device");
        page.WaitForAssertionOrHung(() => Assert.Contains("the database is locked", page.Markup));

        Assert.False(ShowsAPin(page, "Tablet"));
    }

    [Theory]
    [InlineData(null, "", null)]               // only the name of the camera was changed: no write
    [InlineData("admin", "", "admin/second")]  // the user name: with the password that is saved now
    [InlineData(null, "typed", "newer/typed")] // the password: with the user name that is saved now
    [InlineData("admin", "typed", "admin/typed")]
    public void ACamerasLogin_TakesFromThePageOnlyWhatWasChangedThere(string? username, string password, string? after)
    {
        var camera = new Camera { Id = Guid.NewGuid(), Name = "Porch", IpAddress = "192.168.1.10" };
        (string, string)? login = ("older", "first");
        _cameras.Setup(c => c.GetCredentialsAsync(camera.Id)).ReturnsAsync(() => login);
        string? written = null;
        _cameras.Setup(c => c.SetCredentialsAsync(camera.Id, It.IsAny<string>(), It.IsAny<string>()))
            .Callback((Guid _, string u, string p) => written = $"{u}/{p}").Returns(Task.CompletedTask);
        var window = Render<EditCameraModal>(p => p.Add(c => c.Camera, camera));
        login = ("newer", "second");

        window.FindAll("input[type=text]")[0].Change("Garden");
        if (username is not null) window.FindAll("input[type=text]")[2].Change(username);
        window.Find("input[type=password]").Change(password);
        window.Find("button.btn-primary").Click();

        _cameras.Verify(c => c.UpdateAsync(It.Is<Camera>(x => x.Name == "Garden")), Times.Once);
        Assert.Equal(after, written);
    }

    /// <summary>Version 1.3.2 could save a password without a user name. That is no login, and not unreadable either.</summary>
    [Theory]
    [InlineData(false)] // it was like that when the window opened
    [InlineData(true)]  // there was a whole login then, and it is gone now
    public void ACamerasUserName_IsNotSaved_WhenThePasswordForItCannotBeTold(bool wholeAtOpening)
    {
        var camera = new Camera { Id = Guid.NewGuid(), Name = "Porch", IpAddress = "192.168.1.10" };
        (string, string)? login = wholeAtOpening ? ("older", "first") : null;
        _cameras.Setup(c => c.GetCredentialsAsync(camera.Id)).ReturnsAsync(() => login);
        var window = Render<EditCameraModal>(p => p.Add(c => c.Camera, camera));
        Assert.DoesNotContain(Sentence, window.Markup);
        login = null;

        window.FindAll("input[type=text]")[0].Change("Garden");
        window.FindAll("input[type=text]")[2].Change("admin");
        window.Find("button.btn-primary").Click();

        _cameras.Verify(c => c.SetCredentialsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _cameras.Verify(c => c.UpdateAsync(It.IsAny<Camera>()), Times.Never);
        Assert.Contains("Enter the password too", window.Find(".error-banner").TextContent);
    }

    [Fact]
    public void ACamerasPasswordWithoutAUserName_StaysWhenOnlyTheNameOfTheCameraIsChanged()
    {
        var camera = new Camera { Id = Guid.NewGuid(), Name = "Porch", IpAddress = "192.168.1.10" };
        _cameras.Setup(c => c.GetCredentialsAsync(camera.Id)).ReturnsAsync(((string, string)?)null);
        var window = Render<EditCameraModal>(p => p.Add(c => c.Camera, camera));

        window.FindAll("input[type=text]")[0].Change("Garden");
        window.Find("button.btn-primary").Click();

        _cameras.Verify(c => c.UpdateAsync(It.Is<Camera>(x => x.Name == "Garden")), Times.Once);
        _cameras.Verify(c => c.SetCredentialsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("", "", null)]                       // only the name of the camera was changed
    [InlineData("admin", "", "Enter the password too")]
    [InlineData("", "new", "Enter the user name too")]
    [InlineData("admin", "new", null)]
    public void ACamerasLogin_IsReplacedOnlyAsAWhole(string username, string password, string? refused)
    {
        var camera = new Camera { Id = Guid.NewGuid(), Name = "Porch", IpAddress = "192.168.1.10" };
        _cameras.Setup(c => c.IsLoginUnreadableAsync(camera.Id)).ReturnsAsync(true);
        var closed = 0;
        var window = Render<EditCameraModal>(p => p
            .Add(c => c.Camera, camera)
            .Add(c => c.OnClosed, EventCallback.Factory.Create(this, () => { closed++; })));
        Assert.Contains($"The saved login {Sentence}", window.Markup);

        window.FindAll("input[type=text]")[2].Change(username);
        window.Find("input[type=password]").Change(password);
        window.Find("button.btn-primary").Click();

        if (refused is null) Assert.Equal(1, closed);
        else Assert.Contains(refused, window.Find(".error-banner").TextContent);
        _cameras.Verify(c => c.UpdateAsync(It.IsAny<Camera>()), refused is null ? Times.Once() : Times.Never());
        _cameras.Verify(c => c.SetCredentialsAsync(camera.Id, "admin", "new"),
            username == "admin" && password == "new" ? Times.Once() : Times.Never());
        _cameras.Verify(c => c.SetCredentialsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>()),
            username == "admin" && password == "new" ? Times.Once() : Times.Never());
    }
}
