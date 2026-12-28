using ControlMenu.Common.Update;
using Xunit;

namespace ControlMenu.Common.Tests.Update;

/// <summary>The note the launcher leaves for the app: read once, then gone, and never in the way.</summary>
public sealed class UpdateNoteFileTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "cm-note-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateNoteFile _notes;
    private readonly List<string> _problems = [];

    public UpdateNoteFileTests() => _notes = UpdateNoteFile.In(_dataRoot);

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot)) Directory.Delete(_dataRoot, recursive: true);
    }

    private void Put(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_notes.FilePath)!);
        File.WriteAllText(_notes.FilePath, content);
    }

    [Fact]
    public void In_IsTheControlFolderOfTheDataRoot()
    {
        Assert.Equal(Path.Combine(_dataRoot, "control", "update-pending.json"), _notes.FilePath);
    }

    [Fact]
    public void TakeOnce_GivesWhatWasWritten_AndTheNoteIsGone()
    {
        var note = new UpdateNote("1.3.2", "1.3.3", "why not");
        _notes.Write(note);

        Assert.Equal(note, _notes.TakeOnce(_problems.Add));
        Assert.False(File.Exists(_notes.FilePath));
        Assert.Null(_notes.TakeOnce(_problems.Add));
        Assert.Empty(_problems);
    }

    [Fact]
    public void Write_ReplacesAnOlderNote_AndLeavesNothingElse()
    {
        _notes.Write(new UpdateNote("1.3.2", "1.3.3"));
        _notes.Write(new UpdateNote("1.3.2", "1.3.4"));

        Assert.Equal([_notes.FilePath], Directory.GetFiles(Path.GetDirectoryName(_notes.FilePath)!));
        Assert.Equal("1.3.4", _notes.TakeOnce(_problems.Add)?.ToVersion);
    }

    [Fact]
    public void TakeOnce_WithoutANote_SaysNothing()
    {
        Assert.Null(_notes.TakeOnce(_problems.Add));
        Assert.Empty(_problems);
    }

    [Theory]
    [InlineData("{ \"fromVersion\": \"1.3.2\", \"toVers")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    public void TakeOnce_ANoteThatCannotBeUsed_IsReportedAndDeleted(string content)
    {
        Put(content);

        Assert.Null(_notes.TakeOnce(_problems.Add));

        Assert.Contains(_notes.FilePath, Assert.Single(_problems));
        Assert.False(File.Exists(_notes.FilePath));
    }
}
