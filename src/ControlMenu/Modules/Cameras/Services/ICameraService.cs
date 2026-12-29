using ControlMenu.Modules.Cameras.Entities;

namespace ControlMenu.Modules.Cameras.Services;

public interface ICameraService
{
    Task<IReadOnlyList<Camera>> GetAllAsync();
    Task<IReadOnlyList<Camera>> GetEnabledAsync();
    Task<Camera?> GetAsync(Guid id);
    Task<Camera> AddAsync(Camera camera, string username, string password);
    Task UpdateAsync(Camera camera);
    /// <summary>Both empty: the camera needs no login, and a stored one goes.</summary>
    Task SetCredentialsAsync(Guid id, string username, string password);
    /// <summary>Two empty texts for a camera that needs no login; the password alone can be empty, too. Null
    /// if the login cannot be read by this account, or if half of it is missing.</summary>
    Task<(string Username, string Password)?> GetCredentialsAsync(Guid id);
    /// <summary>True if a login is saved that this Windows account cannot read. It has to be entered again.</summary>
    Task<bool> IsLoginUnreadableAsync(Guid id);
    Task DeleteAsync(Guid id);
    Task UpdateLastSeenAsync(Guid id);
    /// <summary>Deletes all cameras and their stored credentials. Fires the change notifier exactly once.</summary>
    Task<int> DeleteAllAsync();
}
