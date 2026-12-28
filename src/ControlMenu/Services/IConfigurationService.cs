using ControlMenu.Data.Entities;

namespace ControlMenu.Services;

public interface IConfigurationService
{
    Task<string?> GetSettingAsync(string key, string? moduleId = null);
    Task SetSettingAsync(string key, string value, string? moduleId = null);
    /// <summary>Null also for a secret that is there and cannot be read, see <see cref="IsSecretUnreadableAsync"/>.</summary>
    Task<string?> GetSecretAsync(string key, string? moduleId = null);

    /// <summary>
    /// True if the secret is saved, but this account cannot open the key it was saved with: the data came
    /// from another Windows account or another PC. A page that has a field for it says so, and an empty
    /// field is then not the person's wish to clear it.
    /// </summary>
    Task<bool> IsSecretUnreadableAsync(string key, string? moduleId = null);

    Task SetSecretAsync(string key, string value, string? moduleId = null);
    Task DeleteSettingAsync(string key, string? moduleId = null);

    /// <summary>
    /// Deletes every setting whose key is in <paramref name="keys"/> within the given module in a
    /// single set-based round-trip (one DELETE), instead of one context open + query per key.
    /// </summary>
    Task DeleteSettingsAsync(IReadOnlyCollection<string> keys, string? moduleId = null);

    Task<IReadOnlyList<Setting>> GetModuleSettingsAsync(string moduleId);
}
