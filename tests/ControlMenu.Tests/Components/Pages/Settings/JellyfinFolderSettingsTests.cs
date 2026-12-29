using Bunit;
using ControlMenu.Common.Paths;
using ControlMenu.Components.Pages.Settings;
using ControlMenu.Modules.Jellyfin.Services;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ControlMenu.Tests.Components.Pages.Settings;

/// <summary>
/// The folders for backups and logs on Settings → Jellyfin, with the real resolver and real files. The
/// folder the tests run in stands for the program folder: a relative path leads there, as in the app.
/// </summary>
public sealed class JellyfinFolderSettingsTests : BunitContext, IDisposable
{
    private const string Backup = "jellyfin_20260101_000000.db";
    private const string Log = "db-update_20260101_000000.log";

    private readonly string _temp = Directory.CreateTempSubdirectory("cm-folders-").FullName;
    private readonly string _relative = "cm-folders-" + Guid.NewGuid().ToString("N");
    private readonly string _inside;
    private readonly string _outside;
    private readonly Dictionary<string, string> _settings = [];
    private readonly Mock<IConfigurationService> _config = new();
    private IDataPathResolver _paths;

    public JellyfinFolderSettingsTests()
    {
        _inside = Path.Combine(Directory.GetCurrentDirectory(), _relative);
        _outside = Path.Combine(_temp, "outside");
        _paths = new InstalledPathResolver(Directory.GetCurrentDirectory(), Path.Combine(_temp, "data"));
        _config.Setup(c => c.GetSettingAsync(It.IsAny<string>(), null)).ReturnsAsync((string key, string? _) => _settings.GetValueOrDefault(key));
        _config.Setup(c => c.SetSettingAsync(It.IsAny<string>(), It.IsAny<string>(), null))
            .Callback((string key, string value, string? _) => _settings[key] = value).Returns(Task.CompletedTask);
        Put(_inside, Backup);
        Put(_inside, Log);
    }

    void IDisposable.Dispose()
    {
        base.Dispose();
        Directory.Delete(_temp, recursive: true);
        Directory.Delete(_inside, recursive: true);
    }

    private static void Put(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), name);
    }

    private IRenderedComponent<JellyfinSettingsSection> Page(FileCarrier? carrier = null)
    {
        Services.AddSingleton(_config.Object);
        Services.AddSingleton(Mock.Of<IJellyfinService>());
        Services.AddSingleton<IJellyfinDirectoryResolver>(new JellyfinDirectoryResolver(_config.Object, _paths) { Carrier = carrier ?? new() });
        return Render<JellyfinSettingsSection>();
    }

    public static TheoryData<int, string, string> Fields => new()
    {
        { 0, "jellyfin-backup-directory", Backup },
        { 1, "jellyfin-log-directory", Log },
    };

    private static void Type(IRenderedComponent<JellyfinSettingsSection> cut, int row, string path)
    {
        cut.FindAll(".settings-section-table input")[row].Change(path);
        cut.FindAll(".settings-section-table input")[row].Blur();
    }

    /// <summary>What stays beside the field, unlike the notice at the end of the page.</summary>
    private static string[] Lasting(IRenderedComponent<JellyfinSettingsSection> cut, int row, string kind) =>
        cut.FindAll(".settings-section-table tbody tr")[row].QuerySelectorAll(kind).Select(e => e.TextContent).ToArray();

    [Theory]
    [MemberData(nameof(Fields))]
    public void AFolderInTheProgramFolder_IsNotSaved_AndThePageSaysWhatToType(int row, string key, string file)
    {
        var old = Path.Combine(_temp, "old");
        Put(old, file);
        _settings[key] = old;
        var cut = Page();

        foreach (var typed in new[] { _relative, _inside, Path.Combine(_outside, "..", "..", Path.GetRelativePath(Path.GetDirectoryName(_temp)!, _inside)) })
        {
            Type(cut, row, typed);

            var notice = cut.FindAll(".alert-danger")[^1].TextContent;
            Assert.Contains("Not saved.", notice);
            Assert.Contains(_inside, notice);
            Assert.Contains("an update of Control Menu deletes what is in it", notice);
            Assert.Contains("Type a full path outside the program folder", notice);
            Assert.Equal(old, _settings[key]);
            Assert.True(File.Exists(Path.Combine(old, file)), "moved all the same");
        }
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void AStoredRelativeFolder_IsExplainedForGood_AndCanBeCorrected(int row, string key, string file)
    {
        _settings[key] = _relative;
        var cut = Page();

        var lasting = Assert.Single(Lasting(cut, row, ".alert-danger"));
        Assert.Contains($"\"{_relative}\" is not a full path. It means {_inside}, which lies in the program folder", lasting);
        Assert.Contains("an update of Control Menu deletes what is in it", lasting);
        Assert.Empty(Lasting(cut, 1 - row, ".alert-danger"));

        // The same folder, written out: it does not become acceptable.
        Type(cut, row, _inside);
        Assert.Equal(_relative, _settings[key]);
        Assert.Single(Lasting(cut, row, ".alert-danger"));

        Type(cut, row, _outside);

        Assert.Equal(_outside, _settings[key]);
        Assert.True(File.Exists(Path.Combine(_outside, file)));
        Assert.False(File.Exists(Path.Combine(_inside, file)));
        Assert.Empty(Lasting(cut, row, ".alert"));
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void WhatWasOnlyCopied_IsSaidForGood_WithTheOldFolder(int row, string key, string file)
    {
        _settings[key] = _relative;
        var cut = Page(new FileCarrier
        {
            Move = (_, _) => throw new UnauthorizedAccessException("made up"),
            Delete = _ => throw new UnauthorizedAccessException("made up"),
        });

        Type(cut, row, _outside);

        Assert.Equal(_outside, _settings[key]);
        Assert.True(File.Exists(Path.Combine(_outside, file)));
        Assert.Contains($"1 files were copied, because they could not be moved. The old copies are still in {_inside}.", Assert.Single(Lasting(cut, row, ".alert-warning")));
        Assert.Contains("Copied 1 files.", cut.FindAll(".alert-success")[^1].TextContent);
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void WhatStayedBehind_IsNamedForGood(int row, string key, string file)
    {
        _settings[key] = _relative;
        var cut = Page(new FileCarrier
        {
            Move = (_, _) => throw new UnauthorizedAccessException("made up"),
            Copy = (_, _) => throw new IOException("made up"),
        });

        Type(cut, row, _outside);

        Assert.Equal(_outside, _settings[key]);
        var lasting = Assert.Single(Lasting(cut, row, ".alert-danger"));
        Assert.Contains($"1 files could be neither moved nor copied and are only in {_inside}: {file} (made up).", lasting);
        Assert.Contains("Control Menu no longer looks there. Move them yourself.", lasting);
    }

    [Fact]
    public void IfTheFolderForTheCardsCannotBeMade_TheOldFolderStays_AndThePageSaysSo()
    {
        var old = Path.Combine(_temp, "old");
        Put(old, Backup);
        Put(Path.Combine(old, "media-cards"), "Movies-20260101-000000.png");
        Put(_outside, "media-cards"); // a file in the way
        _settings["jellyfin-backup-directory"] = old;
        var cut = Page();

        Type(cut, 0, _outside);

        Assert.Contains("Could not save: Could not create target directory", cut.FindAll(".alert-danger")[^1].TextContent);
        Assert.Equal(old, _settings["jellyfin-backup-directory"]);
        Assert.True(File.Exists(Path.Combine(old, Backup)));
        Assert.True(File.Exists(Path.Combine(old, "media-cards", "Movies-20260101-000000.png")));
        Assert.Equal(["media-cards"], Directory.GetFileSystemEntries(_outside).Select(Path.GetFileName));
    }

    [Fact]
    public void WithoutAnInstallation_TheDefaultFoldersAreFine()
    {
        _paths = new DevDataPathResolver(_temp);

        var cut = Page();

        Assert.Empty(Lasting(cut, 0, ".alert"));
        Assert.Empty(Lasting(cut, 1, ".alert"));
    }
}
