using Bunit;
using ControlMenu.Common.Update;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Pages.Setup;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Services.Update;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Components.Pages;

/// <summary>The two pages with the list of time zones, and what the Jellyfin logs make of its values.</summary>
public class TimezoneSettingTests : BunitContext
{
    public TimezoneSettingTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<IEmailService>());
        Services.AddSingleton(Mock.Of<IVelopackUpdateService>());
        Services.AddSingleton(new AppUpdateResult(
            UpdateNoteFile.In(Path.Combine(Path.GetTempPath(), "cm-none")), () => "1.3.2", NullLogger<AppUpdateResult>.Instance));
    }

    private List<string> Values(bool wizard) =>
        (wizard ? Render<WizardWelcome>().FindAll("select option") : Render<GeneralSettings>().FindAll("select option"))
            .Select(o => o.GetAttribute("value")!).Where(v => v == "UTC" || v.Contains(':')).ToList();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachValueOfTheList_GivesTheOffsetItNames(bool wizard)
    {
        var values = Values(wizard);

        Assert.Equal(33, values.Count);
        Assert.All(values, value =>
        {
            var expected = TimeSpan.Zero;
            if (value != "UTC")
            {
                expected = new TimeSpan(int.Parse(value[1..3]), int.Parse(value[4..6]), 0);
                Assert.Contains(value[0], "+-");
                if (value[0] == '-') expected = -expected;
            }
            Assert.Equal(expected, OperationLogger.ParseTimezoneOffset(value));
        });
    }

    [Fact]
    public void BothListsHaveTheSameValues() => Assert.Equal(Values(wizard: false), Values(wizard: true));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("UTC")]
    [InlineData("++05:00")]
    [InlineData("Berlin")]
    public void AnythingElse_IsUtc(string? value) => Assert.Equal(TimeSpan.Zero, OperationLogger.ParseTimezoneOffset(value));
}
