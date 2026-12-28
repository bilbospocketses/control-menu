using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlMenu.Tests.Services;

public class NetworkScanServiceTests
{
    private readonly Mock<IConfigurationService> _mockConfig = new();
    private readonly WsScrcpyService _wsScrcpy;

    public NetworkScanServiceTests()
    {
        // Shared mock so we can stub wsscrcpy-mode / wsscrcpy-url for WsScrcpyService.
        var services = new ServiceCollection();
        services.AddScoped(_ => _mockConfig.Object);
        var provider = services.BuildServiceProvider();
        _wsScrcpy = new WsScrcpyService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new Mock<IHttpClientFactory>().Object,
            NullLogger<WsScrcpyService>.Instance);
    }

    private NetworkScanService CreateService() =>
        new(_wsScrcpy, NullLogger<NetworkScanService>.Instance);

    [Fact]
    public void Initial_Phase_IsIdle()
    {
        var svc = CreateService();
        Assert.Equal(ScanPhase.Idle, svc.Phase);
    }

    [Fact]
    public void Subscribe_WhenIdle_ReceivesNoSnapshotEvents()
    {
        var svc = CreateService();
        var received = new List<ScanEvent>();
        using var sub = svc.Subscribe(e => received.Add(e));
        Assert.Empty(received);
    }

    [Fact]
    public void Subscribe_MidScan_ReceivesSnapshotReplay()
    {
        var svc = CreateService();
        // Simulate a running scan by directly feeding events through the internal bus.
        svc.TestOnlyInject(new ScanStartedEvent(256, 1, 0));
        svc.TestOnlyInject(new ScanProgressEvent(10, 256, 0));
        svc.TestOnlyInject(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "192.168.1.43:5555", "ABC123", "adb-ABC123", "", null)));

        var received = new List<ScanEvent>();
        using var sub = svc.Subscribe(e => received.Add(e));
        // Snapshot replay: last ScanStarted, last ScanProgress, all hits so far.
        Assert.Equal(3, received.Count);
        Assert.IsType<ScanStartedEvent>(received[0]);
        Assert.IsType<ScanProgressEvent>(received[1]);
        Assert.IsType<ScanHitEvent>(received[2]);
    }

    [Fact]
    public void Unsubscribe_StopsReceivingEvents()
    {
        var svc = CreateService();
        var received = new List<ScanEvent>();
        var sub = svc.Subscribe(e => received.Add(e));
        sub.Dispose();
        svc.TestOnlyInject(new ScanProgressEvent(1, 1, 0));
        Assert.Empty(received);
    }

    [Fact]
    public void Hits_ReflectsInjectedHitEvents()
    {
        var svc = CreateService();
        var hit1 = new ScanHit(DiscoverySource.Tcp, "10.0.0.5:5555", "S1", "n1", "", null);
        var hit2 = new ScanHit(DiscoverySource.Mdns, "10.0.0.6:5555", "S2", "n2", "", "aa:bb:cc:dd:ee:ff");
        svc.TestOnlyInject(new ScanStartedEvent(2, 1, 0));
        svc.TestOnlyInject(new ScanHitEvent(hit1));
        svc.TestOnlyInject(new ScanHitEvent(hit2));
        Assert.Equal(2, svc.Hits.Count);
        Assert.Contains(hit1, svc.Hits);
        Assert.Contains(hit2, svc.Hits);
    }

    [Fact]
    public void StartedEvent_ClearsHitsAndProgress()
    {
        var svc = CreateService();
        svc.TestOnlyInject(new ScanStartedEvent(2, 1, 0));
        svc.TestOnlyInject(new ScanHitEvent(new ScanHit(DiscoverySource.Tcp, "x:1", "", "", "", null)));
        svc.TestOnlyInject(new ScanStartedEvent(5, 1, 100));  // second scan starts
        Assert.Empty(svc.Hits);
    }

    [Fact]
    public void ErrorEvent_TransitionsPhaseToIdle_NoReplayForLateSubscribers()
    {
        // ScanErrorEvent is transient by design — start-time failures (e.g.
        // ws-scrcpy-web unreachable) leave the phase Idle so a subsequent
        // retry starts clean. The error surfaces via the at-the-moment
        // subscriber callback; it does not replay.
        var svc = CreateService();
        var firstReceived = new List<ScanEvent>();
        using var firstSub = svc.Subscribe(e => firstReceived.Add(e));
        svc.TestOnlyInject(new ScanErrorEvent("connection refused"));

        Assert.Equal(ScanPhase.Idle, svc.Phase);
        Assert.Single(firstReceived);
        Assert.IsType<ScanErrorEvent>(firstReceived[0]);

        var lateReceived = new List<ScanEvent>();
        using var lateSub = svc.Subscribe(e => lateReceived.Add(e));
        Assert.Empty(lateReceived);
    }

    [Fact]
    public void Subscribe_AfterComplete_ReplaysLastScan()
    {
        var svc = CreateService();
        svc.TestOnlyInject(new ScanStartedEvent(3, 1, 0));
        svc.TestOnlyInject(new ScanHitEvent(new ScanHit(DiscoverySource.Tcp, "10.0.0.5:5555", "", "", "", null)));
        svc.TestOnlyInject(new ScanCompleteEvent(1));

        var received = new List<ScanEvent>();
        using var sub = svc.Subscribe(e => received.Add(e));
        // Phase stays Complete so replay fires: Started, Hit. No progress event was ever sent.
        Assert.Equal(2, received.Count);
        Assert.IsType<ScanStartedEvent>(received[0]);
        Assert.IsType<ScanHitEvent>(received[1]);
    }

    [Fact]
    public void SnapshotReplay_PreservesHitInsertionOrder()
    {
        var svc = CreateService();
        var first = new ScanHit(DiscoverySource.Tcp, "10.0.0.5:5555", "S1", "first", "", null);
        var second = new ScanHit(DiscoverySource.Mdns, "10.0.0.6:5555", "S2", "second", "", null);
        svc.TestOnlyInject(new ScanStartedEvent(2, 1, 0));
        svc.TestOnlyInject(new ScanHitEvent(first));
        svc.TestOnlyInject(new ScanHitEvent(second));

        var received = new List<ScanEvent>();
        using var sub = svc.Subscribe(e => received.Add(e));
        // Expected: Started, Hit(first), Hit(second).
        Assert.Equal(3, received.Count);
        Assert.IsType<ScanStartedEvent>(received[0]);
        Assert.Same(first, ((ScanHitEvent)received[1]).Hit);
        Assert.Same(second, ((ScanHitEvent)received[2]).Hit);
    }

    // -------------------------------------------------------------------------
    // Integration tests — require FakeWsScanServer (Task 8)
    // -------------------------------------------------------------------------

    private async Task ConfigureWsScrcpyForAsync(string baseUrl)
    {
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-mode", It.IsAny<string?>())).ReturnsAsync("external");
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-url", It.IsAny<string?>())).ReturnsAsync(baseUrl);
        await _wsScrcpy.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StartScan_GivesUpOnAServerThatNoLongerAnswers()
    {
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();

        await svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });

        // With both values set .NET sends pings and ends the connection when no answer comes; with the
        // default, an endless timeout, it never looks whether the other side is still there.
        var options = svc.TestOnlySocket!.Options;
        // timing: allow -- compares a setting, nothing waits here
        Assert.Equal(TimeSpan.FromSeconds(15), options.KeepAliveTimeout);
        Assert.True(options.KeepAliveInterval > TimeSpan.Zero);
    }

    [Fact]
    public async Task MalformedHit_DoesNotKillReceiveLoop()
    {
        // Regression for issue #9: a scan.hit missing required fields used to
        // throw KeyNotFoundException inside ParseServerMessage, which bubbled up
        // and tore down the whole receive loop. Every subsequent device was
        // silently dropped. Now a bad frame logs and the loop keeps running.
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();

        var received = new List<ScanEvent>();
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = svc.Subscribe(e =>
        {
            received.Add(e);
            if (e is ScanCompleteEvent) complete.TrySetResult();
        });

        var startTask = svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });
        var serverSocket = await fakeServer.GetClientAsync();
        await fakeServer.ReceiveAsync<System.Text.Json.JsonElement>(serverSocket);  // drain scan.start

        await fakeServer.SendAsync(serverSocket, new { type = "scan.started", totalHosts = 6, totalSubnets = 1, startedAt = 0L });

        // Hit 1 — missing serial + name entirely (TypeScript partial with undefined values).
        await fakeServer.SendAsync(serverSocket, new { type = "scan.hit", source = "tcp", address = "10.0.0.5:5555" });

        // Hit 2 — well-formed. MUST arrive: the whole point is the loop survives hit 1.
        await fakeServer.SendAsync(serverSocket, new { type = "scan.hit", source = "mdns", address = "10.0.0.6:5555", serial = "abc", name = "adb-abc", label = "" });

        await fakeServer.SendAsync(serverSocket, new { type = "scan.complete", found = 2 });

        await startTask;
        // scan.complete is the last frame the server sends; once it has been dispatched every
        // earlier event is already in `received`, so there is nothing left to sleep for.
        await AsyncSignal.ArrivesAsync(complete.Task);

        var hits = received.OfType<ScanHitEvent>().Select(e => e.Hit).ToList();
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.Address == "10.0.0.5:5555" && h.Serial == "" && h.Name == "");
        Assert.Contains(hits, h => h.Address == "10.0.0.6:5555" && h.Serial == "abc");
        Assert.Contains(received, e => e is ScanCompleteEvent);
    }

    [Fact]
    public async Task StartScan_HappyPath_StreamsEvents()
    {
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();

        var received = new List<ScanEvent>();
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = svc.Subscribe(e =>
        {
            received.Add(e);
            if (e is ScanCompleteEvent) complete.TrySetResult();
        });

        var subnets = new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) };
        var startTask = svc.StartScanAsync(subnets);

        var serverSocket = await fakeServer.GetClientAsync();

        // Verify the client sent scan.start with the raw subnet string.
        var clientMsg = await fakeServer.ReceiveAsync<System.Text.Json.JsonElement>(serverSocket);
        Assert.Equal("scan.start", clientMsg.GetProperty("type").GetString());
        var sentSubnets = clientMsg.GetProperty("subnets");
        Assert.Equal(1, sentSubnets.GetArrayLength());
        Assert.Equal("10.0.0.0/29", sentSubnets[0].GetString());

        // Server scripts the reply sequence.
        await fakeServer.SendAsync(serverSocket, new { type = "scan.started", totalHosts = 6, totalSubnets = 1, startedAt = 0L });
        await fakeServer.SendAsync(serverSocket, new { type = "scan.progress", @checked = 3, total = 6, foundSoFar = 0 });
        await fakeServer.SendAsync(serverSocket, new { type = "scan.hit", source = "tcp", address = "10.0.0.5:5555", serial = "xyz", name = "adb-xyz", label = "" });
        await fakeServer.SendAsync(serverSocket, new { type = "scan.complete", found = 1 });

        await startTask;
        // Wait for the terminal frame rather than guessing at drain time.
        await AsyncSignal.ArrivesAsync(complete.Task);

        Assert.Contains(received, e => e is ScanStartedEvent started && started.TotalHosts == 6);
        Assert.Contains(received, e => e is ScanProgressEvent p && p.Checked == 3);
        Assert.Contains(received, e => e is ScanHitEvent h && h.Hit.Address == "10.0.0.5:5555" && h.Hit.Source == DiscoverySource.Tcp);
        Assert.Contains(received, e => e is ScanCompleteEvent c && c.Found == 1);
        Assert.Equal(ScanPhase.Complete, svc.Phase);
    }

    [Fact]
    public async Task StartScan_WhenUnreachable_EmitsScanError()
    {
        // Configure a URL that isn't listening (random free port, no server).
        var unreachablePort = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        unreachablePort.Start();
        var port = ((System.Net.IPEndPoint)unreachablePort.LocalEndpoint).Port;
        unreachablePort.Stop();
        await ConfigureWsScrcpyForAsync($"http://localhost:{port}");

        var svc = CreateService();
        var received = new List<ScanEvent>();
        using var sub = svc.Subscribe(e => received.Add(e));

        await svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });

        Assert.Contains(received, e => e is ScanErrorEvent err && err.Reason.Contains("unreachable"));
        Assert.Equal(ScanPhase.Idle, svc.Phase);  // error does NOT transition to Scanning
    }

    [Fact]
    public async Task StartScan_UsesTheUrlConfiguredNow_NotTheOneCachedAtStartup()
    {
        // Startup resolved a port with nothing on it; the user then pointed the setting at a
        // running ws-scrcpy-web. Reading the value cached at StartAsync kept dialling the dead
        // port -- a scan that could never connect, with a Settings field claiming otherwise.
        var dead = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        dead.Start();
        var deadPort = ((System.Net.IPEndPoint)dead.LocalEndpoint).Port;
        dead.Stop();
        await ConfigureWsScrcpyForAsync($"http://localhost:{deadPort}");

        await using var fakeServer = new FakeWsScanServer();
        _mockConfig.Setup(c => c.GetSettingAsync("wsscrcpy-url", It.IsAny<string?>()))
                   .ReturnsAsync(fakeServer.Url);

        var svc = CreateService();
        var received = new List<ScanEvent>();
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = svc.Subscribe(e =>
        {
            received.Add(e);
            if (e is ScanCompleteEvent) complete.TrySetResult();
        });

        var startTask = svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });
        var serverSocket = await fakeServer.GetClientAsync();
        await fakeServer.ReceiveAsync<System.Text.Json.JsonElement>(serverSocket);  // drain scan.start
        await fakeServer.SendAsync(serverSocket, new { type = "scan.complete", found = 0 });

        await startTask;
        await AsyncSignal.ArrivesAsync(complete.Task);

        Assert.DoesNotContain(received, e => e is ScanErrorEvent);
    }

    [Fact]
    public async Task StartScan_WhileScanning_Throws()
    {
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = svc.Subscribe(e => { if (e is ScanStartedEvent) started.TrySetResult(); });

        var subnets = new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) };
        var first = svc.StartScanAsync(subnets);
        var serverSocket = await fakeServer.GetClientAsync();
        await fakeServer.ReceiveAsync<object>(serverSocket);
        await fakeServer.SendAsync(serverSocket, new { type = "scan.started", totalHosts = 6, totalSubnets = 1, startedAt = 0L });
        await AsyncSignal.ArrivesAsync(started.Task);  // Phase has flipped to Scanning

        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.StartScanAsync(subnets));
    }

    // -------------------------------------------------------------------------
    // Task 9 — CancelAsync + cancel/drop integration tests
    // -------------------------------------------------------------------------

    // Small helper: create a TCS that completes when a matching event arrives.
    // Avoids Task.Delay timing flakiness in drain/phase assertions.
    private static (Task<T> task, IDisposable sub) WaitForEvent<T>(INetworkScanService svc) where T : ScanEvent
    {
        var tcs = new TaskCompletionSource<T>();
        var sub = svc.Subscribe(e =>
        {
            if (e is T match) tcs.TrySetResult(match);
        });
        return (tcs.Task, sub);
    }

    [Fact]
    public async Task Cancel_DuringScanning_TransitionsThroughDraining()
    {
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();

        var (startedTask, startedSub) = WaitForEvent<ScanStartedEvent>(svc);
        using var startedSubDisposable = startedSub;

        var startTask = svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });
        var serverSocket = await fakeServer.GetClientAsync();
        var startMsg = await fakeServer.ReceiveAsync<object>(serverSocket);  // drain scan.start
        await fakeServer.SendAsync(serverSocket, new { type = "scan.started", totalHosts = 6, totalSubnets = 1, startedAt = 0L });

        // Wait for scan.started to flow through Dispatch so Phase flips to Scanning.
        await AsyncSignal.ArrivesAsync(startedTask);
        Assert.Equal(ScanPhase.Scanning, svc.Phase);

        // Subscribe BEFORE calling Cancel so we catch the Draining + Cancelled events.
        var (canceledTask, canceledSub) = WaitForEvent<ScanCanceledEvent>(svc);
        using var canceledSubDisposable = canceledSub;

        await svc.CancelAsync();

        // Server receives scan.cancel, scripts draining + cancelled replies.
        var cancelMsg = await fakeServer.ReceiveAsync<System.Text.Json.JsonElement>(serverSocket);
        Assert.Equal("scan.cancel", cancelMsg.GetProperty("type").GetString());
        await fakeServer.SendAsync(serverSocket, new { type = "scan.draining" });
        await fakeServer.SendAsync(serverSocket, new { type = "scan.cancelled", found = 0 });

        await AsyncSignal.ArrivesAsync(canceledTask);
        Assert.Equal(ScanPhase.Cancelled, svc.Phase);
    }

    [Fact]
    public async Task Cancel_WhenIdle_IsNoOp()
    {
        // Before any scan, _ws is null → CancelAsync returns silently.
        await ConfigureWsScrcpyForAsync("http://localhost:8000");
        var svc = CreateService();
        await svc.CancelAsync();  // must not throw
        Assert.Equal(ScanPhase.Idle, svc.Phase);
    }

    [Fact]
    public async Task WsDropsMidScan_ForcesCancelled()
    {
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();

        var (startedTask, startedSub) = WaitForEvent<ScanStartedEvent>(svc);
        using var startedSubDisposable2 = startedSub;

        var startTask2 = svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });
        var serverSocket = await fakeServer.GetClientAsync();
        var startMsg2 = await fakeServer.ReceiveAsync<object>(serverSocket);
        await fakeServer.SendAsync(serverSocket, new { type = "scan.started", totalHosts = 6, totalSubnets = 1, startedAt = 0L });
        await AsyncSignal.ArrivesAsync(startedTask);

        // Subscribe before forcing the drop.
        var (canceledTask, canceledSub) = WaitForEvent<ScanCanceledEvent>(svc);
        using var canceledSubDisposable2 = canceledSub;

        // Server-side close without sending scan.cancelled — simulates container restart.
        // CloseOutputAsync sends the Close frame without waiting for the client echo;
        // this avoids a handshake race between the server-side test code and the
        // receive loop's finally-block CloseAsync. The SUT sees a Close frame and
        // dispatches ScanCanceledEvent — that's all we need to verify.
        await serverSocket.CloseOutputAsync(System.Net.WebSockets.WebSocketCloseStatus.EndpointUnavailable, "boom", CancellationToken.None);

        await AsyncSignal.ArrivesAsync(canceledTask);
        Assert.Equal(ScanPhase.Cancelled, svc.Phase);
    }

    [Fact]
    public async Task WsClosesAbnormallyAfterComplete_DoesNotDispatchExtraEvents()
    {
        // Regression: ws-scrcpy-web sometimes closes the WS abruptly after
        // scan.complete (no proper close handshake). We must not dispatch
        // spurious ScanCanceled / ScanError events that would overwrite the
        // Complete phase and surface a misleading error toast.
        await using var fakeServer = new FakeWsScanServer();
        await ConfigureWsScrcpyForAsync(fakeServer.Url);
        var svc = CreateService();

        var (completeTask, completeSub) = WaitForEvent<ScanCompleteEvent>(svc);
        using var completeSubDisposable = completeSub;

        var startTask = svc.StartScanAsync(new[] { new ParsedSubnet("10.0.0.0/29", "10.0.0.0/29", 6) });
        var serverSocket = await fakeServer.GetClientAsync();
        await fakeServer.ReceiveAsync<System.Text.Json.JsonElement>(serverSocket);  // drain scan.start

        await fakeServer.SendAsync(serverSocket, new { type = "scan.started", totalHosts = 6, totalSubnets = 1, startedAt = 0L });
        await fakeServer.SendAsync(serverSocket, new { type = "scan.complete", found = 0 });

        await AsyncSignal.ArrivesAsync(completeTask);
        Assert.Equal(ScanPhase.Complete, svc.Phase);

        // Subscribe AFTER Complete fires to catch anything the receive loop might dispatch
        // in response to the upcoming abnormal close.
        var extraEvents = new List<ScanEvent>();
        var spurious = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var extraSub = svc.Subscribe(e =>
        {
            // Ignore the snapshot replay (ScanStarted already fired)
            if (e is ScanStartedEvent or ScanHitEvent) return;
            extraEvents.Add(e);
            if (e is ScanCanceledEvent or ScanErrorEvent) spurious.TrySetResult();
        });

        // Abort the server socket without a close frame — simulates the
        // ws-scrcpy-web abrupt-close behavior.
        serverSocket.Abort();

        // Absence cannot be awaited, so bound the wait explicitly: the receive loop gets a real
        // window to notice the aborted socket and (wrongly) dispatch something.
        await AsyncSignal.NeverArrivesAsync(
            spurious.Task, "an abrupt close after scan.complete must not dispatch Cancelled/Error");

        Assert.Equal(ScanPhase.Complete, svc.Phase);
        Assert.DoesNotContain(extraEvents, e => e is ScanCanceledEvent);
        Assert.DoesNotContain(extraEvents, e => e is ScanErrorEvent);
    }
}
