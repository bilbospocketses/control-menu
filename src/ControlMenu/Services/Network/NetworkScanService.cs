using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ControlMenu.Services;
using Microsoft.Extensions.Logging;

namespace ControlMenu.Services.Network;

public sealed class NetworkScanService : INetworkScanService
{
    private readonly object _lock = new();
    private readonly List<Subscriber> _subscribers = new();
    private readonly List<ScanHit> _hits = new();
    private ScanStartedEvent? _lastStarted;
    private ScanProgressEvent? _lastProgress;

    private readonly WsScrcpyService _wsscrcpy;
    private readonly ILogger<NetworkScanService> _logger;

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _scanCts;

    private readonly WsScrcpyAccess _access;

    public NetworkScanService(WsScrcpyService wsscrcpy, WsScrcpyAccess access, ILogger<NetworkScanService> logger)
    {
        _wsscrcpy = wsscrcpy;
        _access = access;
        _logger = logger;
    }

    public ScanPhase Phase { get; private set; } = ScanPhase.Idle;

    public IReadOnlyList<ScanHit> Hits
    {
        get { lock (_lock) return _hits.ToList(); }
    }

    public IDisposable Subscribe(Action<ScanEvent> onEvent)
    {
        var sub = new Subscriber(onEvent, this);

        // Snapshot everything under the lock to avoid a race with Dispatch
        // mutating _hits / _lastStarted / _lastProgress while we iterate.
        // Callbacks fire OUTSIDE the lock so a slow subscriber can't block
        // the producer. ScanErrorEvent is transient by design — it leaves
        // Phase=Idle so later subscribers see a clean "ready" state; errors
        // surface via at-the-moment notification, not replay.
        ScanPhase phase;
        ScanStartedEvent? started;
        ScanProgressEvent? progress;
        List<ScanHit> hitsSnapshot;
        lock (_lock)
        {
            _subscribers.Add(sub);
            phase = Phase;
            started = _lastStarted;
            progress = _lastProgress;
            hitsSnapshot = _hits.ToList();
        }

        if (phase != ScanPhase.Idle)
        {
            if (started is not null) onEvent(started);
            if (progress is not null) onEvent(progress);
            foreach (var hit in hitsSnapshot) onEvent(new ScanHitEvent(hit));
        }
        return sub;
    }

    // Test hook. Only visible to ControlMenu.Tests via [InternalsVisibleTo].
    internal void TestOnlyInject(ScanEvent evt) => Dispatch(evt);

    // Test hook: the socket of the latest scan.
    internal ClientWebSocket? TestOnlySocket { get { lock (_lock) return _ws; } }

    // Test hook: done when nothing more comes from the latest scan.
    internal Task TestOnlyReceiving { get; private set; } = Task.CompletedTask;

    private void Dispatch(ScanEvent evt)
    {
        Subscriber[] snapshot;
        lock (_lock)
        {
            switch (evt)
            {
                case ScanStartedEvent started:
                    Phase = ScanPhase.Scanning;
                    _lastStarted = started;
                    _lastProgress = null;
                    _hits.Clear();
                    break;
                case ScanProgressEvent p:
                    _lastProgress = p;
                    break;
                case ScanHitEvent h:
                    _hits.Add(h.Hit);
                    break;
                case ScanDrainingEvent:
                    Phase = ScanPhase.Draining;
                    break;
                case ScanCompleteEvent:
                    Phase = ScanPhase.Complete;
                    break;
                case ScanCanceledEvent:
                    Phase = ScanPhase.Cancelled;
                    break;
                case ScanErrorEvent:
                    Phase = ScanPhase.Idle;
                    break;
            }
            snapshot = _subscribers.ToArray();
        }
        foreach (var s in snapshot) s.Invoke(evt);
    }

    public async Task StartScanAsync(IReadOnlyList<ParsedSubnet> subnets, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (Phase is ScanPhase.Scanning or ScanPhase.Draining)
                throw new InvalidOperationException("scan already in progress");
        }

        string? baseUrl = null;
        try
        {
            // For the messages, and to tell a wrong address from one where nobody answers. Inside the
            // try because the read touches the database.
            baseUrl = await _wsscrcpy.GetBaseUrlAsync(ct);
            _ = new UriBuilder(baseUrl).Uri;
        }
        catch (Exception ex)
        {
            Dispatch(new ScanErrorEvent($"invalid ws-scrcpy-web URL '{baseUrl ?? "(unresolved)"}': {ex.Message}"));
            return;
        }

        ClientWebSocket ws;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            ws = await _access.ConnectAsync("/ws-scan", cts.Token);
        }
        catch (Exception ex)
        {
            cts.Dispose();
            Dispatch(new ScanErrorEvent(ex is WsScrcpyRefusedException
                ? ex.Message
                : $"ws-scrcpy-web unreachable at {baseUrl} — {ex.Message}"));
            return;
        }

        // Stash before sending scan.start — cancellation path in Task 9 will need them.
        lock (_lock)
        {
            _ws?.Dispose();
            _scanCts?.Dispose();
            _ws = ws;
            _scanCts = cts;
        }

        var startJson = JsonSerializer.Serialize(new
        {
            type = "scan.start",
            subnets = subnets.Select(s => s.Raw).ToArray(),
        });
        try
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(startJson), WebSocketMessageType.Text, true, cts.Token);
        }
        catch (WebSocketException)
        {
            // It has ended the connection already. The receive loop finds that out, too, and says why.
        }

        // Fire-and-forget receive loop. The loop dispatches events to subscribers
        // and cleans up when the server closes the socket or an exception fires.
        TestOnlyReceiving = Task.Run(() => ReceiveLoopAsync(ws, baseUrl, cts.Token));
    }

    /// <summary>How ws-scrcpy-web closes a WebSocket that is not signed in.</summary>
    private const int SignInRequired = 4401;

    private const string EndedBeforeStart = "ws-scrcpy-web ended the connection before the scan started.";

    private async Task ReceiveLoopAsync(ClientWebSocket ws, string baseUrl, CancellationToken ct)
    {
        // Whether THIS scan has begun, or ended with a word of its own. The phase does not tell: it can
        // still be Complete from the scan before.
        var heard = false;
        var buffer = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                // Loop until EndOfMessage — scan.error with many invalid-subnet
                // details, or scan.hit with a long label, can exceed 8 KiB.
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (!heard)
                    {
                        Dispatch(new ScanErrorEvent((int?)result.CloseStatus == SignInRequired
                            ? WsScrcpyAccess.RefusalText(baseUrl) : EndedBeforeStart));
                    }
                    // Server closed cleanly without dispatching scan.complete /
                    // scan.cancelled (SIGTERM'd mid-scan, container restart).
                    // Force Cancelled so subscribers unstick from Scanning.
                    else if (Phase is ScanPhase.Scanning or ScanPhase.Draining)
                    {
                        int count;
                        lock (_lock) count = _hits.Count;
                        Dispatch(new ScanCanceledEvent(count));
                    }
                    return;
                }
                if (ms.Length == 0) continue;

                var json = Encoding.UTF8.GetString(ms.ToArray());
                // Per-message try/catch: a malformed frame from ws-scrcpy-web must
                // not tear down the whole scan. Log and keep receiving.
                try
                {
                    _logger.LogInformation("ws-scan frame: {Json}", LogSafe(json));
                    var evt = ParseServerMessage(json, _logger);
                    if (evt is ScanStartedEvent or ScanCompleteEvent or ScanCanceledEvent or ScanErrorEvent) heard = true;
                    if (evt is not null) Dispatch(evt);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "ws-scan: failed to process frame, skipping. Frame: {Json}", LogSafe(json));
                }
            }

            // It was over before the loop first looked: then nothing above has said so.
            if (!heard && !ct.IsCancellationRequested)
            {
                Dispatch(new ScanErrorEvent((int?)ws.CloseStatus == SignInRequired
                    ? WsScrcpyAccess.RefusalText(baseUrl) : EndedBeforeStart));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Expected on cancel — Task 9 will send scan.cancel and close; no-op here.
        }
        catch (Exception ex)
        {
            // Unexpected drop (upstream crash, container restart). Force Cancelled
            // so listeners can react; preserve buffered hits. But only if we haven't
            // already reached a terminal state — ws-scrcpy-web sometimes closes the
            // WS abruptly after emitting scan.complete (no proper close handshake);
            // that's NOT an error the user needs to see.
            if (!heard)
            {
                Dispatch(new ScanErrorEvent(EndedBeforeStart));
                return;
            }
            if (Phase is not (ScanPhase.Complete or ScanPhase.Cancelled))
            {
                Dispatch(new ScanCanceledEvent(Hits.Count));
                Dispatch(new ScanErrorEvent($"upstream disconnect: {ex.Message}"));
            }
        }
        finally
        {
            try { if (ws.State == WebSocketState.Open) await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None); }
            catch { /* best-effort close */ }
            ws.Dispose();
        }
    }

    // Defensive parse: every field read is tolerant of missing / null / wrong-type
    // values. ws-scrcpy-web's TypeScript interface declares all hit fields as
    // required strings, but a JS emit with an undefined partial drops the key
    // from the JSON payload entirely — which used to throw KeyNotFoundException
    // and tear down the whole receive loop, silently dropping every subsequent
    // device. Hard field reads were the root cause of issue #9.
    private static ScanEvent? ParseServerMessage(string json, ILogger logger)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("type", out var typeProp)) return null;
        var type = typeProp.GetString();
        switch (type)
        {
            case "scan.started":
                return new ScanStartedEvent(
                    GetIntOrDefault(root, "totalHosts"),
                    GetIntOrDefault(root, "totalSubnets"),
                    GetLongOrDefault(root, "startedAt"));
            case "scan.progress":
                return new ScanProgressEvent(
                    GetIntOrDefault(root, "checked"),
                    GetIntOrDefault(root, "total"),
                    GetIntOrDefault(root, "foundSoFar"));
            case "scan.hit":
                var source = GetStringOrDefault(root, "source");
                var address = GetStringOrDefault(root, "address");
                var serial = GetStringOrDefault(root, "serial");
                var name = GetStringOrDefault(root, "name");
                var label = GetStringOrDefault(root, "label");
                logger.LogInformation(
                    "ws-scan hit: source={Source} address={Address} serial={Serial} name={Name} label={Label}",
                    source, address, serial, name, label);
                return new ScanHitEvent(new ScanHit(
                    string.Equals(source, "mdns", StringComparison.OrdinalIgnoreCase)
                        ? DiscoverySource.Mdns : DiscoverySource.Tcp,
                    address, serial, name, label, null));
            case "scan.draining":
                return new ScanDrainingEvent();
            case "scan.complete":
                return new ScanCompleteEvent(GetIntOrDefault(root, "found"));
            case "scan.cancelled":
                return new ScanCanceledEvent(GetIntOrDefault(root, "found"));
            case "scan.error":
                return new ScanErrorEvent(GetStringOrDefault(root, "reason", "unknown"));
            default:
                return null;
        }
    }

    private static string GetStringOrDefault(JsonElement root, string key, string fallback = "")
    {
        if (!root.TryGetProperty(key, out var prop)) return fallback;
        if (prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return fallback;
        if (prop.ValueKind != JsonValueKind.String) return fallback;
        return prop.GetString() ?? fallback;
    }

    private static int GetIntOrDefault(JsonElement root, string key, int fallback = 0)
    {
        if (!root.TryGetProperty(key, out var prop)) return fallback;
        if (prop.ValueKind != JsonValueKind.Number) return fallback;
        return prop.TryGetInt32(out var v) ? v : fallback;
    }

    private static long GetLongOrDefault(JsonElement root, string key, long fallback = 0)
    {
        if (!root.TryGetProperty(key, out var prop)) return fallback;
        if (prop.ValueKind != JsonValueKind.Number) return fallback;
        return prop.TryGetInt64(out var v) ? v : fallback;
    }

    public async Task CancelAsync(CancellationToken ct = default)
    {
        ClientWebSocket? ws;
        lock (_lock)
        {
            ws = _ws;
        }
        if (ws is null || ws.State != WebSocketState.Open) return;

        var msg = Encoding.UTF8.GetBytes("{\"type\":\"scan.cancel\"}");
        try
        {
            await ws.SendAsync(msg, WebSocketMessageType.Text, true, ct);
        }
        catch
        {
            // Server may already be tearing down — cancellation is idempotent and
            // best-effort. The receive loop will dispatch ScanCanceled on its
            // eventual close/drop regardless.
        }
    }

    // Strip line terminators from user-controllable content before logging,
    // preventing log forging via injected CR/LF. See CodeQL rule cs/log-forging.
    private static string LogSafe(string s) => s.ReplaceLineEndings(" ");

    private sealed class Subscriber : IDisposable
    {
        private Action<ScanEvent>? _handler;
        private readonly NetworkScanService _parent;

        public Subscriber(Action<ScanEvent> h, NetworkScanService p)
        {
            _handler = h;
            _parent = p;
        }

        public void Invoke(ScanEvent e) => _handler?.Invoke(e);

        public void Dispose()
        {
            lock (_parent._lock) _parent._subscribers.Remove(this);
            _handler = null;
        }
    }
}
