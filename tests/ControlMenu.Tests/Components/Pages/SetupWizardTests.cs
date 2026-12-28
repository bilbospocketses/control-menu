using AngleSharp.Dom;
using Bunit;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Components.Shared.Cameras;
using ControlMenu.Modules.Cameras.Network;
using ControlMenu.Modules.Cameras.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>
/// The wizard's own navigation: what Next, Back and Skip store. The Devices and Dependencies
/// steps are stubbed -- they scan the network and the disk, and none of that is under test here.
/// The Cameras step is the real one, because the wizard holds a reference to it, over mocks; it
/// scans only when its button is clicked.
/// </summary>
public class SetupWizardTests : BunitContext
{
    private readonly Mock<IConfigurationService> _config = new();

    public SetupWizardTests()
    {
        ComponentFactories.AddStub<WizardDevices>();
        ComponentFactories.AddStub<DiscoveredCamerasPanel>();
        ComponentFactories.AddStub<WizardDependencies>();
        Services.AddSingleton(_config.Object);
        Services.AddSingleton(Mock.Of<IEmailService>());

        var cameras = new Mock<ICameraService>();
        cameras.Setup(c => c.GetAllAsync()).ReturnsAsync([]);
        Services.AddSingleton(cameras.Object);
        Services.AddSingleton(Mock.Of<ICameraScanService>());
        Services.AddSingleton(Mock.Of<ICameraChangeNotifier>());
        Services.AddSingleton(new SubnetDetectionClient(null!, null!));
    }

    private static IElement Button(IRenderedComponent<SetupWizard> cut, string text) =>
        cut.FindAll(".wizard-nav button").Single(b => b.TextContent.Contains(text));

    /// <summary>Goes forward with Next until the named step's heading shows.</summary>
    private IRenderedComponent<SetupWizard> OpenStep(string heading)
    {
        var cut = Render<SetupWizard>();
        Button(cut, "Get Started").Click();
        for (var step = 0; step < 5 && !cut.Markup.Contains($"<h2>{heading}</h2>"); step++)
            Button(cut, "Next").Click();
        Assert.Contains($"<h2>{heading}</h2>", cut.Markup);
        _config.Invocations.Clear();
        return cut;
    }

    private void VerifyNeverSaved(string key) =>
        _config.Verify(c => c.SetSettingAsync(key, It.IsAny<string>(), It.IsAny<string?>()), Times.Never);

    /// <summary>The settings written since the step was opened.</summary>
    private string[] SavedKeys() =>
        [.. _config.Invocations
            .Where(i => i.Method.Name is nameof(IConfigurationService.SetSettingAsync) or nameof(IConfigurationService.SetSecretAsync))
            .Select(i => (string)i.Arguments[0]!)];

    [Theory]
    [InlineData("Jellyfin Media Server", "http://127.0.0.1:8096")]
    [InlineData("Email Notifications", "smtp.gmail.com")]
    public void Skip_MovesOn_AndSavesNothingThatWasTyped(string step, string placeholder)
    {
        var cut = OpenStep(step);

        cut.Find($"input[placeholder='{placeholder}']").Change("half-typed");
        cut.Find("input[type=number]").Change("7");
        Button(cut, "Skip").Click();

        Assert.Empty(SavedKeys());
        Assert.DoesNotContain($"<h2>{step}</h2>", cut.Markup);
    }

    [Fact]
    public void Detect_ClearsTheOldContainerName_WhenTheFileHasNone()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var compose = Path.Combine(dir, "docker-compose.yml");
            File.WriteAllText(compose, $"services:\n  jellyfin:\n    volumes:\n      - {dir}:/config\n");
            var cut = OpenStep("Jellyfin Media Server");

            cut.Find("input[placeholder='/path/to/docker-compose.yml']").Change(compose);
            cut.FindAll("button").Single(b => b.TextContent.Contains("Detect")).Click();

            _config.Verify(c => c.SetSettingAsync("jellyfin-compose-path", compose, It.IsAny<string?>()), Times.Once);
            _config.Verify(c => c.DeleteSettingAsync("jellyfin-container-name", It.IsAny<string?>()), Times.Once);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private const string ComposeField = "input[placeholder='/path/to/docker-compose.yml']";

    [Fact]
    public void Next_StaysOnJellyfin_AndDoesNotSaveAComposePathThatCannotBeUsed()
    {
        var cut = OpenStep("Jellyfin Media Server");

        cut.Find(ComposeField).Change(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "docker-compse.yml"));
        cut.Find("input[placeholder='http://127.0.0.1:8096']").Change("http://jf:8096");
        Button(cut, "Next").Click();

        VerifyNeverSaved("jellyfin-compose-path");
        Assert.Contains("<h2>Jellyfin Media Server</h2>", cut.Markup);
        Assert.Contains("File not found", cut.Markup);
        // The other fields are saved, as with a retention that is refused.
        _config.Verify(c => c.SetSettingAsync("jellyfin-base-url", "http://jf:8096", It.IsAny<string?>()), Times.Once);

        Button(cut, "Skip").Click();
        Assert.Contains("<h2>Email Notifications</h2>", cut.Markup);
    }

    [Fact]
    public void Back_LeavesJellyfin_WithoutSavingAComposePathThatCannotBeUsed()
    {
        var cut = OpenStep("Jellyfin Media Server");

        cut.Find(ComposeField).Change(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "docker-compse.yml"));
        Button(cut, "Back").Click();

        VerifyNeverSaved("jellyfin-compose-path");
        Assert.DoesNotContain("<h2>Jellyfin Media Server</h2>", cut.Markup);
    }

    [Fact]
    public void Next_SavesAComposePathTogetherWithWhatTheFileSays()
    {
        // The path alone would leave the container and database of the file before it in use.
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var compose = Path.Combine(dir, "docker-compose.yml");
            File.WriteAllText(compose, $"services:\n  jellyfin:\n    container_name: media\n    volumes:\n      - {dir}:/config\n");
            var cut = OpenStep("Jellyfin Media Server");

            cut.Find(ComposeField).Change(compose);
            Button(cut, "Next").Click();

            _config.Verify(c => c.SetSettingAsync("jellyfin-compose-path", compose, It.IsAny<string?>()), Times.Once);
            _config.Verify(c => c.SetSettingAsync("jellyfin-container-name", "media", It.IsAny<string?>()), Times.Once);
            _config.Verify(c => c.SetSettingAsync("jellyfin-db-path", Path.Combine(dir, "data", "jellyfin.db"), It.IsAny<string?>()), Times.Once);
            Assert.Contains("<h2>Email Notifications</h2>", cut.Markup);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("Next")]
    [InlineData("Back")]
    public void NextAndBack_SaveWhatWasTyped(string button)
    {
        var cut = OpenStep("Email Notifications");

        cut.Find("input[placeholder='smtp.gmail.com']").Change("mail.example.com");
        Button(cut, button).Click();

        _config.Verify(c => c.SetSettingAsync("smtp-server", "mail.example.com", It.IsAny<string?>()), Times.Once);
        Assert.DoesNotContain("<h2>Email Notifications</h2>", cut.Markup);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("366")]
    public void Next_StaysOnJellyfin_AndDoesNotSaveARetentionOutsideOneTo365(string typed)
    {
        var cut = OpenStep("Jellyfin Media Server");

        cut.Find("input[type=number]").Change(typed);
        Button(cut, "Next").Click();

        VerifyNeverSaved("jellyfin-backup-retention-days");
        Assert.Contains("<h2>Jellyfin Media Server</h2>", cut.Markup);
        Assert.Contains("between 1 and 365 days", cut.Markup);
    }

    [Fact]
    public void Next_SavesARetentionOf365()
    {
        var cut = OpenStep("Jellyfin Media Server");

        cut.Find("input[type=number]").Change("365");
        Button(cut, "Next").Click();

        _config.Verify(c => c.SetSettingAsync("jellyfin-backup-retention-days", "365", It.IsAny<string?>()), Times.Once);
        Assert.Contains("<h2>Email Notifications</h2>", cut.Markup);
    }

    [Fact]
    public void Back_LeavesJellyfin_WithoutSavingARetentionOutsideOneTo365()
    {
        var cut = OpenStep("Jellyfin Media Server");

        cut.Find("input[type=number]").Change("0");
        Button(cut, "Back").Click();

        VerifyNeverSaved("jellyfin-backup-retention-days");
        Assert.DoesNotContain("<h2>Jellyfin Media Server</h2>", cut.Markup);
    }
}
