using System.Globalization;
using System.Text.RegularExpressions;

namespace ControlMenu.Tests.Components;

/// <summary>The colors in the style files, read as text: that each name exists, and that writing on a color can be read.</summary>
public partial class ThemeColorTests
{
    private static readonly string App = Path.Combine(RepoRoot(), "src", "ControlMenu");
    private static readonly Dictionary<string, string> Light = Declarations(Read("wwwroot/css/theme.css"), ":root");
    private static readonly Dictionary<string, string> Dark = Declarations(Read("wwwroot/css/theme.css"), "[data-theme=\"dark\"]");

    [Fact]
    public void EveryColorExists()
    {
        var used = new[] { "*.razor", "*.css" }.SelectMany(p => Directory.EnumerateFiles(App, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(App, f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "lib"))
            .SelectMany(f => Used().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Where(name => !name.StartsWith("--bs-", StringComparison.Ordinal) && !name.StartsWith("--cm-", StringComparison.Ordinal))
            .ToHashSet();

        Assert.Contains("--accent-color", used); // it did read them
        Assert.Empty(used.Where(name => !Light.ContainsKey(name) || !Dark.ContainsKey(name)).Order());
    }

    private const string Styles = "wwwroot/css/app.css";
    private const string Stepper = "Components/Pages/Setup/WizardStepper.razor";

    public static TheoryData<string, string, bool> Places
    {
        get
        {
            var rows = new TheoryData<string, string, bool>();
            foreach (var (file, rule) in new[]
            {
                (Stepper, ".stepper-item.completed .stepper-dot"), (Stepper, ".stepper-item.active .stepper-dot"),
                ("Components/Layout/TopBar.razor.css", ".update-badge .badge"),
                ("Components/Shared/Scanner/ScanProgressChip.razor.css", ".scan-chip.draining"),
                (Styles, ".source-badge"), (Styles, ".btn-primary"), (Styles, ".btn-danger"), (Styles, ".btn-success"),
                (Styles, ".status-ok"), (Styles, ".status-error"),
                (Styles, ".btn-pill-success"), (Styles, ".btn-pill-success:hover"), (Styles, ".btn-pill-primary"), (Styles, ".btn-pill-primary:hover"),
                (Styles, ".job-status-badge.running"), (Styles, ".job-status-badge.cancelled"), // spelling: allow (the name of the class)
            })
            {
                rows.Add(file, rule, false);
                rows.Add(file, rule, true);
            }
            return rows;
        }
    }

    /// <summary>4.5 is what the accessibility guidelines (WCAG, AA) ask for.</summary>
    [Theory]
    [MemberData(nameof(Places))]
    public void WritingOnColor_CanBeRead(string file, string rule, bool dark)
    {
        var theme = dark ? new Dictionary<string, string>(Light.Concat(Dark).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value)) : Light;
        var style = Declarations(Read(file), rule);

        var card = Rgba.Parse("var(--card-bg)", theme);
        var ground = Rgba.Parse(style.GetValueOrDefault("background-color") ?? style["background"], theme).Over(card);
        var ink = Rgba.Parse(style["color"], theme).Over(ground);
        var contrast = ink.ContrastTo(ground);

        Assert.True(contrast >= 4.5, $"{contrast:F2}: {ink} on {ground}");
    }

    /// <summary>3 is what the accessibility guidelines (WCAG, AA) ask for a mark that is no writing.</summary>
    [Theory]
    [InlineData("--bg-primary")]
    [InlineData("--content-bg")]
    [InlineData("--sidebar-bg")]
    [InlineData("--topbar-bg")]
    [InlineData("--card-bg")]
    [InlineData("--surface-recessed")]
    [InlineData("--input-bg")]
    public void TheFocusRing_CanBeSeen(string ground)
    {
        var ring = Declarations(Read(Styles), "[tabindex]:not(h1, h2, h3):focus-visible, .form-control:focus-visible")["outline"];
        Assert.StartsWith("2px solid ", ring);

        foreach (var theme in new[] { Light, new(Light.Concat(Dark).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value)) })
        {
            var contrast = Rgba.Parse(ring["2px solid ".Length..], theme).ContrastTo(Rgba.Parse($"var({ground})", theme));
            Assert.True(contrast >= 3, $"{contrast:F2}: {ring} on {ground}");
        }
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(App, file));

    /// <summary>What one rule sets. It must be there exactly once, by itself.</summary>
    private static Dictionary<string, string> Declarations(string css, string rule)
    {
        var found = Assert.Single(Regex.Matches(Comment().Replace(css, ""), @"(?<=[}\s>]|\A)" + Regex.Escape(rule) + @"\s*\{([^}]*)\}"));
        return found.Groups[1].Value.Split(';').Select(d => d.Split(':', 2)).Where(d => d.Length == 2)
            .ToDictionary(d => d[0].Trim(), d => d[1].Trim());
    }

    /// <summary>A color. Channels from 0 to 255, <paramref name="A"/> from 0 to 1.</summary>
    private readonly record struct Rgba(double R, double G, double B, double A)
    {
        public static Rgba Parse(string text, Dictionary<string, string> theme)
        {
            text = text.Trim();
            if (text == "transparent") return default;
            if (Variable().Match(text) is { Success: true } variable)
                return theme.TryGetValue(variable.Groups[1].Value, out var value) ? Parse(value, theme)
                    : variable.Groups[2].Success ? Parse(variable.Groups[2].Value, theme)
                    : default; // set nowhere and nothing in its place: the browser draws no color
            if (Mix().Match(text) is { Success: true } mix)
            {
                var (one, other, share) = (Parse(mix.Groups[1].Value, theme), Parse(mix.Groups[3].Value, theme), Number(mix.Groups[2].Value) / 100);
                var a = one.A * share + other.A * (1 - share);
                double Channel(double x, double y) => a == 0 ? 0 : (x * one.A * share + y * other.A * (1 - share)) / a;
                return new(Channel(one.R, other.R), Channel(one.G, other.G), Channel(one.B, other.B), a);
            }
            if (Function().Match(text) is { Success: true } rgba)
                return new(Number(rgba.Groups[1].Value), Number(rgba.Groups[2].Value), Number(rgba.Groups[3].Value), Number(rgba.Groups[4].Value));
            Assert.Matches("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$", text);
            var hex = text.Length == 4 ? string.Concat(text[1..].Select(c => $"{c}{c}")) : text[1..];
            double Part(int at) => int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new(Part(0), Part(2), Part(4), 1);
        }

        public Rgba Over(Rgba below) => new(R * A + below.R * (1 - A), G * A + below.G * (1 - A), B * A + below.B * (1 - A), 1);

        public double ContrastTo(Rgba other)
        {
            var (one, two) = (Light, other.Light);
            return (Math.Max(one, two) + 0.05) / (Math.Min(one, two) + 0.05);
        }

        private double Light => 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
        private static double Linear(double channel) => channel / 255 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        public override string ToString() => $"rgb({R:F0}, {G:F0}, {B:F0})";
    }

    [GeneratedRegex(@"var\((--[A-Za-z0-9-]+)")]
    private static partial Regex Used();
    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();
    [GeneratedRegex(@"\Avar\((--[A-Za-z0-9-]+)\s*(?:,\s*(.+))?\)\z")]
    private static partial Regex Variable();
    [GeneratedRegex(@"\Acolor-mix\(in srgb,\s*(.+?)\s+([0-9.]+)%,\s*(.+)\)\z")]
    private static partial Regex Mix();
    [GeneratedRegex(@"\Argba\(\s*([0-9.]+),\s*([0-9.]+),\s*([0-9.]+),\s*([0-9.]+)\s*\)\z")]
    private static partial Regex Function();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("The repo's root was not found above the tests.");
    }
}
