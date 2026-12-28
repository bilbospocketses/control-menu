namespace ControlMenu.Modules.Imaging.Services;

/// <summary>
/// Saves a result next to its source for the browsers that have no save dialog. Nobody was asked
/// about replacing anything, so an existing file is never written over.
/// </summary>
public static class OutputFile
{
    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="path"/>, or, when that name is taken, to
    /// <c>name (1).ext</c>, <c>name (2).ext</c> and so on. Returns the path written.
    /// </summary>
    public static async Task<string> WriteNewAsync(string path, byte[] bytes)
    {
        await using var file = CreateNew(path);
        await file.WriteAsync(bytes);
        return file.Name;
    }

    private static FileStream CreateNew(string path)
    {
        // CreateNew rather than a check beforehand: the file system decides, so a file that
        // appears in between, or a name that differs only in case, counts as taken too.
        var candidate = path;
        for (var number = 1; ; number++)
        {
            try
            {
                return new FileStream(candidate, FileMode.CreateNew, FileAccess.Write);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Path.Exists(candidate))
            {
                candidate = Path.Combine(
                    Path.GetDirectoryName(path) ?? "",
                    $"{Path.GetFileNameWithoutExtension(path)} ({number}){Path.GetExtension(path)}");
            }
        }
    }
}
