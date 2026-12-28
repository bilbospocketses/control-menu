using System.Runtime.Versioning;
using System.Xml.Linq;
using ControlMenu.Services;
using ControlMenu.Tests.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlMenu.Tests.Services;

/// <summary>
/// The same with DPAPI, as the installed app protects its keys. A key file that DPAPI refuses stands
/// for one of another account: that account is not there in a test.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UnreadableSecretWindowsTests : IDisposable
{
    private readonly string _keys = Path.Combine(Path.GetTempPath(), "cm-keys-" + Guid.NewGuid().ToString("N"));
    private readonly InMemoryDbContextFactory _dbFactory = TestDbContextFactory.CreateFactory();
    private readonly List<ServiceProvider> _starts = [];

    public void Dispose()
    {
        foreach (var start in _starts) start.Dispose();
        _dbFactory.Dispose();
        Directory.Delete(_keys, recursive: true);
    }

    private ConfigurationService Start()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(_keys))
            .SetApplicationName("ControlMenu")
            .ProtectKeysWithDpapi();
        var provider = services.BuildServiceProvider();
        _starts.Add(provider);
        return new ConfigurationService(_dbFactory,
            new SecretStore(provider.GetRequiredService<IDataProtectionProvider>()), NullLogger<ConfigurationService>.Instance);
    }

    [Fact]
    public async Task AKeyFileThatDpapiRefuses_LeavesNoSecret_AndANewOneCanBeSaved()
    {
        Directory.CreateDirectory(_keys);
        await Start().SetSecretAsync("smtp-password", "hunter2");
        Assert.Equal("hunter2", await Start().GetSecretAsync("smtp-password"));

        var file = Assert.Single(Directory.GetFiles(_keys, "key-*.xml"));
        var key = XDocument.Load(file);
        var secret = Assert.Single(key.Descendants("value"));
        var bytes = Convert.FromBase64String(secret.Value);
        bytes[^1] ^= 0xFF;
        secret.Value = Convert.ToBase64String(bytes);
        key.Save(file);

        var now = Start();
        Assert.Null(await now.GetSecretAsync("smtp-password"));
        Assert.True(await now.IsSecretUnreadableAsync("smtp-password"));

        await now.SetSecretAsync("smtp-password", "correct horse");
        Assert.Equal("correct horse", await Start().GetSecretAsync("smtp-password"));
    }
}
