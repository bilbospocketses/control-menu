using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlMenu.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>
/// One of several accounts that use the same keys folder, as after a change of the Windows account.
/// Each encrypts its keys with a certificate of its own, so the real key ring finds the key files of
/// the others and cannot open them. On Windows the app does the same with DPAPI, which binds a key
/// file to the account that made it.
/// </summary>
public sealed class KeyRingAccount : IDisposable
{
    private readonly string _keysFolder;
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly X509Certificate2 _certificate;
    private readonly List<ServiceProvider> _starts = [];

    public KeyRingAccount(string keysFolder)
    {
        _keysFolder = keysFolder;
        var now = DateTimeOffset.UtcNow;
        _certificate = new CertificateRequest($"CN={Guid.NewGuid():N}", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
    }

    /// <summary>What this account gets at a new start of the app: the keys are read from the folder again.</summary>
    public SecretStore Start()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(_keysFolder))
            .SetApplicationName("ControlMenu")
            .ProtectKeysWithCertificate(_certificate);
        var provider = services.BuildServiceProvider();
        _starts.Add(provider);
        return new SecretStore(provider.GetRequiredService<IDataProtectionProvider>());
    }

    public void Dispose()
    {
        foreach (var start in _starts) start.Dispose();
        _certificate.Dispose();
        _rsa.Dispose();
    }
}
