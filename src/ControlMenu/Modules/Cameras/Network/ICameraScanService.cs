using ControlMenu.Services.Network;

namespace ControlMenu.Modules.Cameras.Network;

public interface ICameraScanService
{
    ScanPhase Phase { get; }
    /// <summary>Why the latest scan ended early; null if it did not, was canceled, or a new one runs.
    /// Kept, because a page can open the panel for it only after the scan has failed.</summary>
    string? Failure { get; }
    IReadOnlyList<CameraScanHit> Hits { get; }
    IDisposable Subscribe(Action<CameraScanEvent> onEvent);
    Task StartScanAsync(IReadOnlyList<ParsedSubnet> subnets, CancellationToken ct = default);
    /// <summary>
    /// Runs ONVIF WS-Discovery only against the supplied subnets, skipping the
    /// TCP-554 RTSP sweep. Same Phase transitions, event bus, and Hits accumulation
    /// as <see cref="StartScanAsync"/>. Used by the Setup Wizard's Cameras step
    /// where the parallel to WizardDevices is mDNS-only quick discovery.
    /// </summary>
    Task StartOnvifOnlyScanAsync(IReadOnlyList<ParsedSubnet> subnets, CancellationToken ct = default);
    Task CancelAsync(CancellationToken ct = default);
}
