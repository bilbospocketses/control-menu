using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControlMenu.Services.Network;

public sealed record DetectedSubnet(
    [property: JsonPropertyName("cidr")] string Cidr,
    [property: JsonPropertyName("hostCount")] int HostCount,
    [property: JsonPropertyName("source")] string Source);

public class SubnetDetectionClient(WsScrcpyAccess wsScrcpy)
{
    /// <summary>Why ws-scrcpy-web did not answer the last call, in words for the user; null if it was no refusal.</summary>
    public virtual string? Refusal { get; private set; }

    /// <summary>
    /// Queries ws-scrcpy-web's <c>GET /api/devices/scan/subnet</c> endpoint
    /// (which runs <c>SubnetDetector.detectSubnet()</c> on the ws-scrcpy-web host).
    /// Returns the detected subnet, or null if the server returns a non-2xx or
    /// the call fails for any reason.
    /// </summary>
    public virtual async Task<DetectedSubnet?> DetectAsync(CancellationToken ct = default)
    {
        Refusal = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var resp = await wsScrcpy.GetAsync("/api/devices/scan/subnet", cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "null") return null;
            var detected = JsonSerializer.Deserialize<DetectedSubnet>(json);
            // From inside a container it cannot tell, and answers without a network.
            return string.IsNullOrWhiteSpace(detected?.Cidr) ? null : detected;
        }
        catch (WsScrcpyRefusedException ex)
        {
            Refusal = ex.Message;
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }
}
