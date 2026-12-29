using System.Text.RegularExpressions;
using Bunit;
using ControlMenu.Components.Layout;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Components.Shared.Settings;
using ControlMenu.Data.Entities;
using ControlMenu.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Match = System.Text.RegularExpressions.Match;

namespace ControlMenu.Tests.Components;

/// <summary>
/// What a person needs who does not see the page or does not use a mouse: each field, link, button, picture and
/// frame has a name, and the place of the focus can be seen. Most rows read the pages as text, all of them at once.
/// </summary>
public partial class NamesAndFocusTests : BunitContext
{
    private static readonly string App = Path.Combine(RepoRoot(), "src", "ControlMenu");

    private static IEnumerable<(string Name, string Text)> Files(string pattern) =>
        Directory.EnumerateFiles(App, pattern, SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetRelativePath(App, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Name.Split('/').Any(part => part is "bin" or "obj" or "lib"))
            .Select(f => (f.Name, File.ReadAllText(f.Path)));

    /// <summary>The pages without their comments and their code.</summary>
    private static List<(string Name, string Text)> Pages() =>
        [.. Files("*.razor").Select(f => (f.Name, Regex.Replace(Comment().Replace(f.Text, ""), @"^@code\b.*", "", RegexOptions.Singleline | RegexOptions.Multiline)))];

    // A tag up to its end. A ">" inside quotes, as in "e => ...", does not end it.
    private const string Attributes = """(?:[^>"']|"[^"]*"|'[^']*')*""";

    private static MatchCollection Tags(string page, string names) => Regex.Matches(page, $"<(?:{names})\\b{Attributes}>");

    private static bool Has(string tag, string attribute) => Regex.IsMatch(tag, $"\\s{attribute}=");

    private static string? Value(string tag, string attribute) =>
        Regex.Match(tag, $"\\s{attribute}=\"([^\"@]+)\"") is { Success: true } found ? found.Groups[1].Value : null;

    private static string Line(string name, string page, Match tag) => $"{name}: {Regex.Replace(page.Substring(tag.Index, Math.Min(90, tag.Length)), @"\s+", " ")}";

    [Fact]
    public void EachField_HasItsLabel()
    {
        var without = new List<string>();
        var fields = 0;
        foreach (var (name, page) in Pages())
        {
            var around = Regex.Matches(page, $"<label\\b{Attributes}>.*?</label>", RegexOptions.Singleline);
            var labeled = Tags(page, "label|SettingsGridCell").SelectMany(t => new[] { Value(t.Value, "for"), Value(t.Value, "For") }).OfType<string>().ToHashSet();
            foreach (Match field in Tags(page, "input|select|textarea"))
            {
                fields++;
                if (Has(field.Value, "aria-label") || Value(field.Value, "id") is { } id && labeled.Contains(id)
                    || around.Any(l => l.Index < field.Index && field.Index < l.Index + l.Length)) continue;
                without.Add(Line(name, page, field));
            }
        }

        Assert.True(fields > 60, $"only {fields} fields were read");
        Assert.Empty(without);
    }

    [Fact]
    public void EachLabel_BelongsToAField_OrNamesAGroup()
    {
        var loose = new List<string>();
        foreach (var (name, page) in Pages())
        {
            var ids = Tags(page, "input|select|textarea").Select(t => Value(t.Value, "id")).OfType<string>().ToHashSet();
            foreach (Match label in Regex.Matches(page, $"(<label\\b{Attributes}>)(.*?)</label>", RegexOptions.Singleline))
            {
                var tag = label.Groups[1].Value;
                if (tag.Contains("for=\"@For\"")) continue; // of SettingsGridCell: the page that uses the cell says which one, see below
                if (Value(tag, "for") is { } field ? ids.Contains(field)
                    : Tags(label.Groups[2].Value, "input|select|textarea").Count > 0
                      || Value(tag, "id") is { } id && page.Contains($"role=\"group\" aria-labelledby=\"{id}\"")) continue;
                loose.Add(Line(name, page, label));
            }
            loose.AddRange(Tags(page, "SettingsGridCell").Where(c => Value(c.Value, "For") is { } field && !ids.Contains(field)).Select(c => Line(name, page, c)));
        }

        Assert.Empty(loose);
    }

    [Fact]
    public void EachId_IsThereOnce()
    {
        var twice = Pages().SelectMany(p => Tags(p.Text, "[a-z]+").Select(t => Value(t.Value, "id")).OfType<string>()
            .GroupBy(id => id).Where(g => g.Count() > 1).Select(g => $"{p.Name}: {g.Key}"));

        Assert.Empty(twice);
    }

    /// <summary>An icon alone says nothing to somebody who does not see it.</summary>
    [Fact]
    public void EachLinkAndButton_HasAName()
    {
        var without = Pages().SelectMany(p => Regex.Matches(p.Text, $"<(a|NavLink|button)\\b{Attributes}>(.*?)</\\1>", RegexOptions.Singleline)
            .Where(m => Regex.Replace(m.Groups[2].Value, $"<{Attributes}>", "").Trim().Length == 0)
            .Where(m => !Has(m.Value[..(m.Groups[2].Index - m.Index)], "aria-label") && !Has(m.Value[..(m.Groups[2].Index - m.Index)], "title"))
            .Select(m => Line(p.Name, p.Text, m)));

        Assert.Empty(without);
    }

    [Theory]
    [InlineData("iframe", "title")]
    [InlineData("img", "alt")]
    public void EachFrameAndPicture_HasItsText(string tag, string attribute)
    {
        var all = Pages().SelectMany(p => Tags(p.Text, tag).Select(m => (Where: Line(p.Name, p.Text, m), Good: Has(m.Value, attribute)))).ToList();

        Assert.NotEmpty(all);
        Assert.Empty(all.Where(t => !t.Good).Select(t => t.Where));
    }

    // The same as a browser gets it.

    [Fact]
    public void TheLinksOfTheTopBar_SayWhereTheyLead()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var tools = new Mock<IDependencyManagerService>();
        tools.Setup(t => t.GetUpdateAvailableCountAsync()).ReturnsAsync(3);
        Services.AddSingleton(tools.Object);

        var bar = Render<TopBar>();

        Assert.Equal(["Home", "3 update(s) available"], bar.FindAll("a").Select(a => a.GetAttribute("aria-label")));
    }

    [Fact]
    public void TheDeviceForm_HasALabelForEachField()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var form = Render<DeviceForm>(p => p.Add(f => f.Model, new Device { Name = "", MacAddress = "", ModuleId = "m" }));

        var fields = form.FindAll("input, select").Select(f => form.FindAll("label").SingleOrDefault(l => l.GetAttribute("for") == f.Id)?.TextContent.Trim());

        Assert.Equal(["Device Name *", "Device Type", "ADB Port", "MAC Address *", "Serial Number (optional)", "Screen Lock PIN (optional)"], fields);
    }

    [Theory]
    [InlineData(null, "SPAN")]
    [InlineData("smtp-port", "LABEL")]
    public void ACellOfTheSettings_TiesItsLabelToTheField(string? field, string tag)
    {
        var cell = Render(b =>
        {
            b.OpenComponent<SettingsGridCell>(0);
            if (field is not null) b.AddAttribute(1, "For", field);
            b.AddAttribute(2, "Label", (Microsoft.AspNetCore.Components.RenderFragment)(l => l.AddContent(0, "SMTP Port")));
            b.CloseComponent();
        });

        var label = cell.Find(".settings-grid-cell-label");
        Assert.Equal((tag, field), (label.NodeName, label.GetAttribute("for")));
    }

    /// <summary>Headings get the focus only after a change of page, for a screen reader.</summary>
    [Fact]
    public void NothingTakesTheFocusRingAway_ButTheHeadings()
    {
        var without = Files("*.css").Concat(Files("*.razor"))
            .SelectMany(f => Regex.Matches(CssComment().Replace(f.Text, ""), @"([^{}]+)\{[^{}]*outline:\s*(?:none|0)\b[^{}]*\}")
                .Select(m => $"{f.Name}: {m.Groups[1].Value.Trim()}"));

        Assert.Equal(["wwwroot/css/app.css: h1:focus, h2:focus, h3:focus"], without);
    }

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex Comment();
    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssComment();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("The repo's root was not found above the tests.");
    }
}
