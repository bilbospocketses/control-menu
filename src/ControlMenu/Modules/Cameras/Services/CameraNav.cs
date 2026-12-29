namespace ControlMenu.Modules.Cameras.Services;

/// <summary>
/// Loads the cameras for the sidebar again after a change. Registered as a singleton. The sidebar waits for
/// <see cref="Refreshed"/>: when a camera has just changed, the list still has the old names.
/// </summary>
public sealed class CameraNav(IServiceScopeFactory scopes, ILogger<CameraNav> logger)
{
    private readonly Lock _gate = new();
    private Task? _running;
    private bool _again;

    /// <summary>The list, <see cref="CamerasModule.EnabledCameras"/>, is the new one.</summary>
    public event Action? Refreshed;

    /// <summary>
    /// One load at a time, so that no older list comes after a newer one. What changes during a load leads to
    /// exactly one more; the task ends after it. Never throws: nobody waits for it after a change.
    /// </summary>
    public Task RefreshAsync()
    {
        lock (_gate)
        {
            _again = true;
            return _running ??= Task.Run(LoadAsync);
        }
    }

    private async Task LoadAsync()
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_again)
                {
                    _running = null;
                    return;
                }
                _again = false;
            }

            try
            {
                using var scope = scopes.CreateScope();
                CamerasModule.EnabledCameras = CamerasModule.ProjectEnabledNav(
                    await scope.ServiceProvider.GetRequiredService<ICameraService>().GetAllAsync());
                Refreshed?.Invoke();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to refresh camera sidebar nav after a camera change");
            }
        }
    }
}
