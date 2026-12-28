using ControlMenu.Common.Paths;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>Paths as in an installed copy: the program folder and the data folder are apart.</summary>
internal sealed class InstalledPathResolver(string program, string data) : IDataPathResolver
{
    private readonly TestPathResolver _data = new(data);

    public string GetInstallRoot() => program;
    public string GetCurrentDir() => Path.Combine(program, "current");
    public string GetDataRoot() => data;
    public string GetConfigDir() => _data.GetConfigDir();
    public string GetDbPath() => _data.GetDbPath();
    public string GetAppConfigPath() => _data.GetAppConfigPath();
    public string GetDependenciesDir() => _data.GetDependenciesDir();
    public string GetLogsDir() => _data.GetLogsDir();
    public string GetKeysDir() => _data.GetKeysDir();
    public string GetJellyfinBackupsDir() => _data.GetJellyfinBackupsDir();
}
