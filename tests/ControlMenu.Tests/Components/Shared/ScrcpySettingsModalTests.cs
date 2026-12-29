using System.Text.RegularExpressions;
using Bunit;
using ControlMenu.Components.Shared;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Moq;

namespace ControlMenu.Tests.Components.Shared;

/// <summary>"Stream Settings" of a phone or TV: how the window opens and closes.</summary>
public partial class ScrcpySettingsModalTests : BunitContext
{
    private const string Open = "controlMenu.openDialog";
    private const string Close = "controlMenu.closeDialog";

    private readonly ListLogger<ScrcpySettingsModal> _log = new();
    private int _connected;

    public ScrcpySettingsModalTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<string[]>("codecSupport.detect").SetResult(["h264"]);
        Services.AddSingleton(Mock.Of<IConfigurationService>());
        Services.AddSingleton(Mock.Of<IScrcpyProbeService>());
        Services.AddSingleton<ILogger<ScrcpySettingsModal>>(_log);
    }

    private IRenderedComponent<ScrcpySettingsModal> Window() => Render<ScrcpySettingsModal>(p => p
        .Add(m => m.DeviceId, Guid.NewGuid()).Add(m => m.DeviceName, "Living Room TV").Add(m => m.Udid, "192.168.1.7:5555")
        .Add(m => m.OnConnectStream, _ => { _connected++; }));

    private string[] Asked() => [.. JSInterop.Invocations.Select(i => i.Identifier).Where(i => i != "codecSupport.detect")];

    [Fact]
    public async Task Open_CallsOurOwnFunction()
    {
        var cut = Window();

        await cut.InvokeAsync(cut.Instance.OpenAsync);

        Assert.Equal([Open], Asked());
    }

    [Fact]
    public void Close_CallsOurOwnFunction()
    {
        Window().Find(".modal-close").Click();

        Assert.Equal([Close], Asked());
    }

    [Fact]
    public void Connect_StartsTheStream_AndClosesTheWindow()
    {
        Window().Find(".btn-connect").Click();

        Assert.Equal(1, _connected);
        Assert.Equal([Close], Asked());
    }

    [Fact]
    public async Task WhenTheBrowserRefuses_ThePageStays()
    {
        JSInterop.SetupVoid(Open, _ => true).SetException(new JSException("not a dialog"));
        var cut = Window();

        await cut.InvokeAsync(cut.Instance.OpenAsync);

        Assert.Equal("not a dialog", Assert.Single(_log.Entries).Error?.Message);
    }

    /// <summary>.NET 10 looks a name up from <c>window</c> and calls it there, so "X.prototype.y.call" no longer works.</summary>
    [Fact]
    public void NoIdentifierInTheAppContainsPrototype()
    {
        var app = Path.Combine(RepoRoot(), "src", "ControlMenu");
        var calls = new[] { "*.razor", "*.cs" }.SelectMany(p => Directory.EnumerateFiles(app, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(app, f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .SelectMany(f => Call().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).ToList();

        Assert.Contains("filePickerOpen", calls); // it did read them
        Assert.DoesNotContain(calls, name => name.Contains(".prototype."));
    }

    [GeneratedRegex("\\.Invoke(?:Void)?Async(?:<[^(]*>)?\\(\\s*\"([^\"]*)\"")]
    private static partial Regex Call();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("The repo's root was not found above the tests.");
    }
}
