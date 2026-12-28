using System.Collections.Concurrent;
using System.Security.Cryptography;
using ControlMenu.Data;
using ControlMenu.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ControlMenu.Services;

public class ConfigurationService : IConfigurationService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ISecretStore _secretStore;
    private readonly ILogger<ConfigurationService> _logger;

    // Static, because every circuit has its own instance of this service. Two first saves of one
    // key in the same moment both found no row and both added one, and the unique index does not
    // stop that for global settings: their ModuleId is NULL, and SQLite takes NULLs as different.
    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    // The encrypted values that the log has named already. The cameras are read again every few minutes.
    private static readonly ConcurrentDictionary<string, bool> NamedInLog = new();

    public ConfigurationService(IDbContextFactory<AppDbContext> dbFactory, ISecretStore secretStore, ILogger<ConfigurationService> logger)
    {
        _dbFactory = dbFactory;
        _secretStore = secretStore;
        _logger = logger;
    }

    public async Task<string?> GetSettingAsync(string key, string? moduleId = null)
    {
        var setting = await FindSettingAsync(key, moduleId);
        return setting?.Value;
    }

    public Task SetSettingAsync(string key, string value, string? moduleId = null) =>
        WriteAsync(key, value, isSecret: false, moduleId);

    public async Task<string?> GetSecretAsync(string key, string? moduleId = null)
    {
        var setting = await FindSettingAsync(key, moduleId);
        if (setting is null) return null;
        return setting.IsSecret ? DecryptOrNull(setting) : setting.Value;
    }

    public async Task<bool> IsSecretUnreadableAsync(string key, string? moduleId = null) =>
        await FindSettingAsync(key, moduleId) is { IsSecret: true } setting && DecryptOrNull(setting) is null;

    // The keys are bound to one Windows account (ProtectKeysWithDpapi), the database is not. An error here
    // would end the very page on which the secret can be entered again.
    private string? DecryptOrNull(Setting setting)
    {
        try
        {
            return _secretStore.Decrypt(setting.Value);
        }
        catch (CryptographicException ex)
        {
            if (NamedInLog.TryAdd(setting.Value, true))
                _logger.LogWarning("The saved secret {Key} cannot be read by this account, so it counts as not saved until it is entered again: {Reason}",
                    setting.Key, ex.Message);
            return null;
        }
    }

    public async Task SetSecretAsync(string key, string value, string? moduleId = null) =>
        await WriteAsync(key, _secretStore.Encrypt(value), isSecret: true, moduleId);

    private async Task WriteAsync(string key, string storedValue, bool isSecret, string? moduleId)
    {
        await WriteLock.WaitAsync();
        try
        {
            using var db = await _dbFactory.CreateDbContextAsync();
            var rows = await db.Settings
                .Where(s => s.Key == key && s.ModuleId == moduleId)
                .ToListAsync();
            var setting = rows.FirstOrDefault();
            if (setting is null)
            {
                setting = new Setting { Id = Guid.NewGuid(), ModuleId = moduleId, Key = key, Value = storedValue };
                db.Settings.Add(setting);
            }
            setting.Value = storedValue;
            setting.IsSecret = isSecret;
            // Doubles from before the lock: any of them could be the one that is read next.
            db.Settings.RemoveRange(rows.Skip(1));
            await db.SaveChangesAsync();
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Task DeleteSettingAsync(string key, string? moduleId = null) =>
        DeleteSettingsAsync([key], moduleId);

    public async Task DeleteSettingsAsync(IReadOnlyCollection<string> keys, string? moduleId = null)
    {
        if (keys.Count == 0) return;
        var keyList = keys as string[] ?? keys.ToArray();
        await WriteLock.WaitAsync();
        try
        {
            using var db = await _dbFactory.CreateDbContextAsync();
            await db.Settings
                .Where(s => s.ModuleId == moduleId && keyList.Contains(s.Key))
                .ExecuteDeleteAsync();
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<IReadOnlyList<Setting>> GetModuleSettingsAsync(string moduleId)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Settings
            .AsNoTracking()
            .Where(s => s.ModuleId == moduleId)
            .ToListAsync();
    }

    private async Task<Setting?> FindSettingAsync(string key, string? moduleId)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Settings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == key && s.ModuleId == moduleId);
    }
}
