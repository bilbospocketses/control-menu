using Bunit;
using ControlMenu.Common.Update;
using ControlMenu.Components.Pages;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Services;
using ControlMenu.Services.Update;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>The port of the mail server, on the two pages that save it.</summary>
public class MailPortTests : BunitContext
{
    private const string Refused = "The port must be a number from 1 to 65535.";

    private readonly Dictionary<string, string> _stored = new()
    {
        ["smtp-server"] = "mail.example.com", ["smtp-port"] = "2525", ["smtp-username"] = "me",
        ["smtp-from-email"] = "me@example.com", ["notification-email"] = "you@example.com",
    };
    private readonly Mock<IEmailService> _email = new();

    public MailPortTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var config = new Mock<IConfigurationService>();
        config.Setup(c => c.GetSettingAsync(It.IsAny<string>(), null)).ReturnsAsync((string key, string? _) => _stored.GetValueOrDefault(key));
        config.Setup(c => c.GetSecretAsync("smtp-password", null)).ReturnsAsync("secret");
        config.Setup(c => c.SetSettingAsync(It.IsAny<string>(), It.IsAny<string>(), null))
            .Callback((string key, string value, string? _) => _stored[key] = value).Returns(Task.CompletedTask);
        _email.Setup(e => e.SendTestAsync()).ReturnsAsync((true, (string?)null));
        Services.AddSingleton(config.Object);
        Services.AddSingleton(_email.Object);
        Services.AddSingleton(Mock.Of<IVelopackUpdateService>());
        Services.AddSingleton(new AppUpdateResult(
            UpdateNoteFile.In(Path.Combine(Path.GetTempPath(), "cm-none")), () => "1.3.2", NullLogger<AppUpdateResult>.Instance));
    }

    private static AngleSharp.Dom.IElement Port<T>(IRenderedComponent<T> cut) where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.FindAll("input[type=number]").First(i => i.GetAttribute("value") is not "86400");

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("99999")]
    public void Settings_DoNotSaveAPortThatCannotExist(string port)
    {
        var cut = Render<GeneralSettings>();

        Port(cut).Change(port);

        cut.WaitForAssertionOrHung(() =>
        {
            Assert.Contains(Refused, cut.FindAll(".alert-danger")[^1].TextContent);
            Assert.Equal("2525", Port(cut).GetAttribute("value"));
        });
        Assert.Equal("2525", _stored["smtp-port"]);
    }

    /// <summary>The browser gets only what differs from the last drawing: without one that has the typed port, its
    /// field keeps that port.</summary>
    [Fact]
    public async Task Settings_DrawTheRefusedPort_AndThenTheSavedOne()
    {
        var cut = Render<GeneralSettings>();
        var drawn = new List<string?>();
        cut.OnMarkupUpdated += (_, _) => drawn.Add(Port(cut).GetAttribute("value"));

        Port(cut).Change("99999");
        cut.WaitForAssertionOrHung(() =>
        {
            Assert.Contains(Refused, cut.FindAll(".alert-danger")[^1].TextContent);
            Assert.Equal("2525", Port(cut).GetAttribute("value"));
        });

        await cut.InvokeAsync(() => { }); // what listens to the last drawing has run
        Assert.Equal(["99999", "2525"], drawn.Distinct());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("587")]
    [InlineData("65535")]
    [InlineData("")] // cleared: stored empty, and the mail service then takes 587
    public void Settings_SaveAnyOther(string port)
    {
        var cut = Render<GeneralSettings>();

        Port(cut).Change(port);

        Assert.Equal(port, _stored["smtp-port"]);
        Assert.DoesNotContain(Refused, cut.Markup);
    }

    private IRenderedComponent<WizardEmail> Wizard() => Render<WizardEmail>(p => p.Add(w => w.State, new SetupWizard.WizardState()));

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("99999")]
    [InlineData("")] // cleared: the field makes a 0 of it
    public async Task TheWizard_SavesTheRest_ButNotAPortThatCannotExist_AndSendsNoMail(string port)
    {
        var cut = Wizard();
        cut.Find("input[placeholder='smtp.gmail.com']").Change("new.example.com");

        Port(cut).Change(port);

        Assert.Equal(Refused, cut.FindAll(".form-group").Single(g => g.TextContent.Contains("SMTP Port")).QuerySelector(".form-hint")!.TextContent.Trim());
        cut.Find("button").Click();
        await cut.InvokeAsync(cut.Instance.SaveAsync);
        Assert.Equal(("new.example.com", "2525"), (_stored["smtp-server"], _stored["smtp-port"]));
        _email.Verify(e => e.SendTestAsync(), Times.Never);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("587")]
    [InlineData("65535")]
    public void TheWizard_SavesAnyOther_AndSendsTheMail(string port)
    {
        var cut = Wizard();

        Port(cut).Change(port);
        cut.Find("button").Click();

        Assert.Equal(port, _stored["smtp-port"]);
        Assert.DoesNotContain(Refused, cut.Markup);
        _email.Verify(e => e.SendTestAsync(), Times.Once);
    }
}
