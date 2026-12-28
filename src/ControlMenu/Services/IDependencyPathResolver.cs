namespace ControlMenu.Services;

public interface IDependencyPathResolver
{
    /// <summary>
    /// Returns the absolute path to a bundled binary, applying any user-configured override.
    /// Throws <see cref="DependencyNotInstalledException"/> if the binary is not present locally, and
    /// <see cref="InvalidOperationException"/> if it must not run because our files are not beside it
    /// (<see cref="ControlMenu.Modules.ModuleDependency.OwnFiles"/>).
    /// Per the project's "Local Dependencies Only" rule, this is the ONLY supported way to obtain
    /// a path to a bundled binary — never use system PATH, env vars, or "wherever the user installed it".
    /// </summary>
    /// <exception cref="ForeignToolFileException">Something of another Windows account lies in the tool's folder.</exception>
    Task<string> ResolveAsync(string moduleId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Why a tool in <paramref name="toolDir"/> must not be started or changed, or null if it may. For those
    /// who have the folder already and do not go through <see cref="ResolveAsync"/>, which looks itself.
    /// </summary>
    ForeignToolFileException? Refusal(string name, string toolDir) => null;
}

public sealed class DependencyNotInstalledException : Exception
{
    public string ModuleId { get; }
    public string Name { get; }
    public string ExpectedPath { get; }

    public DependencyNotInstalledException(string moduleId, string name, string expectedPath)
        : base($"Dependency '{name}' (module '{moduleId}') is not installed locally. Expected at: {expectedPath}")
    {
        ModuleId = moduleId;
        Name = name;
        ExpectedPath = expectedPath;
    }
}
