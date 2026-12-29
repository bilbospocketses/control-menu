using System.Text.RegularExpressions;
using Bunit;
using ControlMenu.Components.Shared.Scanner;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;

namespace ControlMenu.Tests.Components;

/// <summary>What a person reads is in American spelling, whatever the names in the code are.</summary>
public partial class SpellingOfTheTextsTests : BunitContext
{
    [Fact]
    public void AStoppedNetworkScan_IsCanceled() => Assert.Equal("canceled — 3 found", PageText.Of(
        Render<ScanProgressChip>(p => p.Add(c => c.Phase, ScanPhase.Cancelled).Add(c => c.FoundSoFar, 3))).Trim()); // spelling: allow (the name in the code)

    /// <summary>What an imaging page says after a closed "save" dialog. The text stands in each page once.</summary>
    [Theory]
    [InlineData("FormatConverter")]
    [InlineData("IconConverter")]
    [InlineData("ImageResize")]
    [InlineData("MagicWand")]
    [InlineData("SvgRasterize")]
    [InlineData("Tracing")]
    public void ASaveThatWasStopped_IsCanceled(string page)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ControlMenu", "Modules", "Imaging", "Pages", page + ".razor"));

        Assert.Equal("Save canceled", Assert.Single(SaveCanceled().Matches(source)).Value);
    }

    [GeneratedRegex("(?<=\"[^\"\r\n]*)Save cancel+ed")]
    private static partial Regex SaveCanceled();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("The repo's root was not found above the tests.");
    }
}
