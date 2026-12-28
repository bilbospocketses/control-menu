using ControlMenu.Services;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// The picture programs the tests run for real: magick, potrace and vtracer.
///
///   * On Windows: the bundled ones, from publish/seed/dependencies/&lt;name&gt;, where
///     scripts/dependencies/fetch-&lt;name&gt;.ps1 puts them. Each folder is copied whole, because
///     magick reads the policy.xml beside it, and that is the app's own.
///   * On Linux: the installed magick and potrace, from PATH, and the vtracer that
///     scripts/dependencies/linux-tests/fetch-vtracer.ps1 puts in the repo's own cache. The bundle
///     is made of Windows programs. The app's policy.xml counts there too, through
///     MAGICK_CONFIGURE_PATH.
///
/// So the tests show our arguments and our reading of the answers on every system, but the bundled
/// VERSIONS on Windows only.
///
/// A missing program is a failure, not a skip: whatever asks for it gets an exception that names
/// it. Tests that need no program, or another one, are not touched by that.
/// </summary>
internal sealed class PictureTools : IDependencyPathResolver
{
    private readonly Dictionary<string, string?> _programs;
    private readonly string _root;

    /// <param name="root">A folder of the test; the Windows bundle is copied into it.</param>
    /// <param name="names">The programs the code under test may ask for.</param>
    public PictureTools(string root, params string[] names)
    {
        _root = root;
        if (!OperatingSystem.IsWindows())
            Environment.SetEnvironmentVariable("MAGICK_CONFIGURE_PATH", Path.Combine(AppContext.BaseDirectory, "magick-config"));

        _programs = names.ToDictionary(n => n, n => OperatingSystem.IsWindows() ? CopyBundled(n, root) : FindOnLinux(n));
    }

    public Task<string> ResolveAsync(string moduleId, string name, CancellationToken cancellationToken = default)
    {
        if (moduleId != "imaging" || !_programs.TryGetValue(name, out var path))
            throw new DependencyNotInstalledException(moduleId, name, "<not a program these tests know>");

        return Task.FromResult(path ?? throw new DependencyNotInstalledException(moduleId, name, OperatingSystem.IsWindows()
            ? $"<run scripts/dependencies/fetch-{name}.ps1 first>"
            : name == "vtracer"
                ? "<run scripts/dependencies/linux-tests/fetch-vtracer.ps1 first>"
                : $"<{name} is not installed on this computer>"));
    }

    /// <summary>Runs magick directly, to make a source picture or to look at a result.</summary>
    public async Task<CommandResult> MagickAsync(params string[] args)
    {
        var result = await new CommandExecutor().ExecuteResolvedAsync(this, "imaging", "magick", args);
        Assert.True(result.ExitCode == 0, $"magick {string.Join(' ', args)}: {result.StandardError}");
        return result;
    }

    /// <summary>One file with two pictures: an animated GIF or WEBP, or a TIFF with two pages.</summary>
    /// <param name="between">What magick does to the second picture, such as moving it.</param>
    public async Task<byte[]> TwoFramesAsync(string format, byte[] firstPng, byte[] secondPng, params string[] between)
    {
        var first = await WriteAsync(firstPng);
        var second = await WriteAsync(secondPng);
        var both = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        await MagickAsync([first, "(", second, .. between, ")", $"{format}:{both}"]);
        return await File.ReadAllBytesAsync(both);
    }

    /// <summary>Puts a picture in a file without an extension, so that magick goes by its content.</summary>
    public async Task<string> WriteAsync(byte[] picture)
    {
        var file = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(file, picture);
        return file;
    }

    private static string? FindOnLinux(string name) => name == "vtracer"
        ? FoldersAbove().Select(folder => Path.Combine(folder, "scripts", "dependencies", "cache", "vtracer-linux", name)).FirstOrDefault(File.Exists)
        : (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);

    /// <summary>From the folder of the tests up to the root; the repo is one of them.</summary>
    private static IEnumerable<string> FoldersAbove()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            yield return dir.FullName;
    }

    private static string? CopyBundled(string name, string root)
    {
        var staged = FoldersAbove().Select(folder => Path.Combine(folder, "publish", "seed", "dependencies", name))
            .FirstOrDefault(folder => File.Exists(Path.Combine(folder, $"{name}.exe")));
        if (staged is null)
            return null;

        // <root>/dependencies/<name>, the same layout as in the installed app.
        var target = Path.Combine(root, "dependencies", name);
        CopyDirectory(staged, target);
        return Path.Combine(target, $"{name}.exe");
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.EnumerateDirectories(source))
            CopyDirectory(sub, Path.Combine(dest, Path.GetFileName(sub)));
    }
}
