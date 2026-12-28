using Bunit;
using ControlMenu.Modules.Utilities.Pages;
using ControlMenu.Modules.Utilities.Services;
using ControlMenu.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Modules.Utilities;

/// <summary>What the File Unblocker page shows for the numbers PowerShell gives back.</summary>
public class FileUnblockerPageTests : BunitContext
{
    private readonly string _folder = Path.GetTempPath();

    private IRenderedComponent<FileUnblocker> UnblockWithAnswer(string output)
    {
        var executor = new Mock<ICommandExecutor>();
        var answer = new CommandResult(0, output, "", false);
        executor.Setup(e => e.ExecuteAsync("powershell", It.IsAny<string>(), null, default)).ReturnsAsync(answer);
        executor.Setup(e => e.ExecuteAsync("powershell", It.IsAny<IReadOnlyList<string>>(), null, default)).ReturnsAsync(answer);
        Services.AddSingleton<IFileUnblockService>(new OnEverySystem(new FileUnblockService(executor.Object)));

        var cut = Render<FileUnblocker>();
        cut.Find("input[type=text]").Change(_folder);
        cut.Find("button.btn-primary").Click();
        return cut;
    }

    [Fact]
    public void AllUnblocked_ShowsTheGreenLine()
    {
        var cut = UnblockWithAnswer("3 0");

        Assert.Contains("unblocked 3 file(s)", cut.Find(".success-panel").TextContent);
        Assert.Empty(cut.FindAll(".error-panel"));
    }

    [Fact]
    public void SomeNotUnblocked_ShowsBothNumbers_AndNoGreenLine()
    {
        var cut = UnblockWithAnswer("2 1");

        Assert.Empty(cut.FindAll(".success-panel"));
        Assert.Contains("2 unblocked, 1 could not be", cut.Find(".error-panel").TextContent);
    }

    [Fact]
    public void NoAnswer_ShowsNoGreenLine()
    {
        var cut = UnblockWithAnswer("");

        Assert.Empty(cut.FindAll(".success-panel"));
        Assert.NotEmpty(cut.Find(".error-panel").TextContent.Trim());
    }

    /// <summary>The page offers its button only on Windows; here it does everywhere.</summary>
    private sealed class OnEverySystem(IFileUnblockService inner) : IFileUnblockService
    {
        public bool IsSupported => true;

        public Task<UnblockResult> UnblockDirectoryAsync(string directoryPath, CancellationToken ct = default) =>
            inner.UnblockDirectoryAsync(directoryPath, ct);
    }
}
