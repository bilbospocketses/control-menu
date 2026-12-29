using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// A picked file comes as one message. What is too large for it has to be refused in the browser, before it
/// is read: the message itself would only be cut off. The script is read as text here.
/// </summary>
public partial class PickedFileSizeTests
{
    private static readonly string Script = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ControlMenu", "wwwroot", "js", "file-picker.js"));

    [Fact]
    public void TheLargestFileThatIsTaken_FitsIntoOneMessage()
    {
        var limit = long.Parse(Limit().Match(Script).Groups[1].Value.Replace("_", ""), CultureInfo.InvariantCulture);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControlMenuPages();
        using var provider = services.BuildServiceProvider();
        // The options are those of Blazor's own hub, and its type is not public.
        var hub = typeof(CircuitOptions).Assembly.GetType("Microsoft.AspNetCore.Components.Server.ComponentHub", throwOnError: true)!;
        var type = typeof(IOptions<>).MakeGenericType(typeof(HubOptions<>).MakeGenericType(hub));
        var allowed = ((HubOptions)type.GetProperty("Value")!.GetValue(provider.GetRequiredService(type))!).MaximumReceiveMessageSize;

        Assert.Equal(24_000_000, limit);
        // Base64 makes 4 bytes out of 3. One MiB is for the name and the wrapping.
        Assert.True(limit / 3 * 4 + 1024 * 1024 <= allowed, $"{limit} bytes do not fit into {allowed}");
    }

    [Fact]
    public void ATooLargeFile_IsRefusedBeforeItIsRead_WithAPlainText()
    {
        var refusal = Script.IndexOf("if (file.size > largestPickedFile)", StringComparison.Ordinal);

        Assert.InRange(refusal, 0, Script.IndexOf("file.arrayBuffer()", StringComparison.Ordinal));
        // Of an Error, Blazor would put the JavaScript stack behind the message, and the page would show it.
        Assert.StartsWith("throw `${file.name} is ", Script[refusal..].Split('\n')[1].Trim());
        Assert.Contains("MB. The file picker takes files up to 24 MB. For a larger one, enter its path instead.`;", Script);
    }

    [GeneratedRegex("const largestPickedFile = ([0-9_]+);")]
    private static partial Regex Limit();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("The repo's root was not found above the tests.");
    }
}
