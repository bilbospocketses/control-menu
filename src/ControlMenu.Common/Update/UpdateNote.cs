using System.Text.Json;

namespace ControlMenu.Common.Update;

/// <summary>
/// What the launcher leaves for the app that starts after an update was asked for.
/// </summary>
/// <param name="FromVersion">The version that was installed when the update was asked for.</param>
/// <param name="ToVersion">The downloaded version, or null if none was found.</param>
/// <param name="Failure">Why the installation could not even be started, or null if it was.</param>
public sealed record UpdateNote(string? FromVersion, string? ToVersion, string? Failure = null);

/// <summary>
/// The file with the <see cref="UpdateNote"/>. The launcher writes it, the app reads it once. It says
/// only what was asked for: whether the update went in is seen from the version that then runs.
/// </summary>
public sealed class UpdateNoteFile(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string FilePath { get; } = path;

    /// <summary>The note's place under the data root: <c>control/update-pending.json</c>.</summary>
    public static UpdateNoteFile In(string dataRoot) =>
        new(Path.Combine(dataRoot, "control", "update-pending.json"));

    /// <summary>
    /// Writes the note under another name and moves it into place, so that half a note is never read.
    /// Replaces an older note. Throws if the file cannot be written.
    /// </summary>
    public void Write(UpdateNote note)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var unfinished = FilePath + ".tmp";
        File.WriteAllText(unfinished, JsonSerializer.Serialize(note, Json));
        File.Move(unfinished, FilePath, overwrite: true);
    }

    /// <summary>
    /// Reads the note and deletes it. Null if there is none, or if it cannot be read; the second case
    /// is reported to <paramref name="problem"/>. Never throws.
    /// </summary>
    public UpdateNote? TakeOnce(Action<string> problem)
    {
        if (!File.Exists(FilePath)) return null;

        UpdateNote? note = null;
        try
        {
            note = JsonSerializer.Deserialize<UpdateNote>(File.ReadAllText(FilePath), Json);
            if (note is { ToVersion: null, Failure: null }) note = null;
            if (note is null) problem($"the update note {FilePath} says nothing");
        }
        catch (Exception ex)
        {
            problem($"the update note {FilePath} cannot be read: {ex.Message}");
        }

        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex)
        {
            problem($"the update note {FilePath} cannot be deleted: {ex.Message}");
        }

        return note;
    }
}
