using ControlMenu.Modules;

namespace ControlMenu.Services;

public class DependencyPathResolver : IDependencyPathResolver
{
    private readonly IReadOnlyList<IToolModule> _modules;
    private readonly IConfigurationService _config;
    private readonly ForeignToolFiles _foreignFiles;

    public DependencyPathResolver(IReadOnlyList<IToolModule> modules, IConfigurationService config, ForeignToolFiles foreignFiles)
    {
        _modules = modules;
        _config = config;
        _foreignFiles = foreignFiles;
    }

    public ForeignToolFileException? Refusal(string name, string toolDir) => _foreignFiles.Refusal(name, toolDir);

    public async Task<string> ResolveAsync(string moduleId, string name, CancellationToken cancellationToken = default)
    {
        var module = _modules.FirstOrDefault(m => m.Id == moduleId)
            ?? throw new DependencyNotInstalledException(moduleId, name,
                $"<unknown module '{moduleId}'>");

        var dep = module.Dependencies.FirstOrDefault(d => d.Name == name)
            ?? throw new DependencyNotInstalledException(moduleId, name,
                $"<dependency '{name}' not declared in module '{moduleId}'>");

        if (dep.InstallPath is null)
            throw new DependencyNotInstalledException(moduleId, name,
                $"<dependency '{name}' has no InstallPath; cannot be a local binary>");

        var customPath = await _config.GetSettingAsync($"dep-path-{name}");
        var installDir = InstallPathResolver.Resolve(dep.InstallPath, customPath);

        var exeName = InstallPathResolver.WithExecutableSuffix(dep.ExecutableName);

        if (Refusal(name, installDir) is { } refusal) throw refusal;

        var exePath = Path.Combine(installDir, exeName);
        if (!File.Exists(exePath))
            throw new DependencyNotInstalledException(moduleId, name, exePath);

        // Set right at the start; if that failed, the tool does not run.
        if (OwnToolFiles.IsAppFolder(dep, installDir) && !OwnToolFiles.AreInPlace(dep, installDir))
            throw new InvalidOperationException(
                $"{name} is not used, because {string.Join(", ", dep.OwnFiles.Keys)} in {installDir} is not the one of Control Menu. "
                + "Restart Control Menu to put it there again; the log says why if that fails.");

        return exePath;
    }
}
