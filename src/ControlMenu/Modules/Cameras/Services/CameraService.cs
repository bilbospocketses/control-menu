using System.Globalization;
using System.Text.RegularExpressions;
using ControlMenu.Data;
using ControlMenu.Modules.Cameras.Entities;
using ControlMenu.Services;
using Microsoft.EntityFrameworkCore;

namespace ControlMenu.Modules.Cameras.Services;

public partial class CameraService : ICameraService
{
    private const string Module = "cameras";
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IConfigurationService _config;
    private readonly ICameraChangeNotifier _notifier;
    private readonly TimeProvider _timeProvider;

    /// <param name="timeProvider">Clock behind the <c>LastSeen</c> stamps. Registered as
    /// <see cref="TimeProvider.System"/> in DI; injecting it lets tests assert that a bump actually
    /// moves the stamp without sleeping past the ~15.6ms resolution of the system clock.</param>
    public CameraService(
        IDbContextFactory<AppDbContext> dbFactory,
        IConfigurationService config,
        ICameraChangeNotifier notifier,
        TimeProvider timeProvider)
    {
        _dbFactory = dbFactory;
        _config = config;
        _notifier = notifier;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<Camera>> GetAllAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Cameras.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
    }

    public async Task<IReadOnlyList<Camera>> GetEnabledAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Cameras.AsNoTracking()
            .Where(c => c.Enabled)
            .OrderBy(c => c.Name)
            .ToListAsync();
    }

    public async Task<Camera?> GetAsync(Guid id)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        return await db.Cameras.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<Camera> AddAsync(Camera camera, string username, string password)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        if (camera.Id == Guid.Empty) camera.Id = Guid.NewGuid();
        if (camera.LastSeen is null) camera.LastSeen = _timeProvider.GetUtcNow().UtcDateTime;
        db.Cameras.Add(camera);
        await db.SaveChangesAsync();
        await StoreLoginAsync(camera.Id, username, password);
        _notifier.NotifyChanged();
        return camera;
    }

    public async Task UpdateAsync(Camera camera)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var existing = await db.Cameras.FindAsync(camera.Id)
            ?? throw new InvalidOperationException($"Camera {camera.Id} not found.");
        // The picture comes from the port in the stream address. It can be another one than the port in the
        // list, so only a changed port goes there.
        var streamUrl = camera.Port == existing.Port ? camera.RtspStreamUrl : WithPort(camera.RtspStreamUrl, camera.Port);
        db.Entry(existing).CurrentValues.SetValues(camera);
        existing.RtspStreamUrl = streamUrl;
        await db.SaveChangesAsync();
        _notifier.NotifyChanged();
    }

    /// <summary>The same address with this port. By text, so that the rest stays as the camera gave it.</summary>
    private static string? WithPort(string? streamUrl, int port) =>
        streamUrl is null ? null : HostAndPort().Replace(streamUrl, "${host}:" + port.ToString(CultureInfo.InvariantCulture), 1);

    [GeneratedRegex(@"\A(?<host>rtsps?://(?:[^/?#@]*@)?(?:\[[^\]]*\]|[^/:?#]*))(?::[0-9]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex HostAndPort();

    public async Task SetCredentialsAsync(Guid id, string username, string password)
    {
        await StoreLoginAsync(id, username, password);
        // go2rtc's config holds the login, so it has to be written again.
        _notifier.NotifyChanged();
    }

    /// <summary>A camera without a login has nothing stored: an encrypted empty text would count as a login
    /// that cannot be read, once another account opens the data.</summary>
    private async Task StoreLoginAsync(Guid id, string username, string password)
    {
        if (username.Length == 0 && password.Length == 0)
        {
            await DeleteLoginAsync(id);
            return;
        }
        await _config.SetSecretAsync($"camera-{id:N}-username", username, Module);
        await _config.SetSecretAsync($"camera-{id:N}-password", password, Module);
    }

    private async Task DeleteLoginAsync(Guid id)
    {
        await _config.DeleteSettingAsync($"camera-{id:N}-username", Module);
        await _config.DeleteSettingAsync($"camera-{id:N}-password", Module);
    }

    public async Task<(string Username, string Password)?> GetCredentialsAsync(Guid id)
    {
        // First: a secret that cannot be read looks like none below.
        if (await IsLoginUnreadableAsync(id)) return null;

        var user = await _config.GetSecretAsync($"camera-{id:N}-username", Module);
        var pass = await _config.GetSecretAsync($"camera-{id:N}-password", Module);
        if (string.IsNullOrEmpty(user) && string.IsNullOrEmpty(pass)) return ("", "");
        return string.IsNullOrEmpty(user) || pass is null ? null : (user, pass);
    }

    public async Task<bool> IsLoginUnreadableAsync(Guid id) =>
        await _config.IsSecretUnreadableAsync($"camera-{id:N}-username", Module)
        || await _config.IsSecretUnreadableAsync($"camera-{id:N}-password", Module);

    public async Task DeleteAsync(Guid id)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var camera = await db.Cameras.FindAsync(id);
        if (camera is null) return;
        db.Cameras.Remove(camera);
        await db.SaveChangesAsync();
        await DeleteLoginAsync(id);
        _notifier.NotifyChanged();
    }

    public async Task UpdateLastSeenAsync(Guid id)
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var camera = await db.Cameras.FindAsync(id);
        if (camera is null) return;
        camera.LastSeen = _timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync();
        _notifier.NotifyChanged();
    }

    public async Task<int> DeleteAllAsync()
    {
        using var db = await _dbFactory.CreateDbContextAsync();
        var cameras = await db.Cameras.ToListAsync();
        if (cameras.Count == 0) return 0;

        db.Cameras.RemoveRange(cameras);
        await db.SaveChangesAsync();

        foreach (var cam in cameras) await DeleteLoginAsync(cam.Id);

        _notifier.NotifyChanged();
        return cameras.Count;
    }
}
