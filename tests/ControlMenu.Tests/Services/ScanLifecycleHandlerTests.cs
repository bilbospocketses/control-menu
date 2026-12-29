using ControlMenu.Data.Entities;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.TestHelpers;
using Moq;

namespace ControlMenu.Tests.Services;

public class ScanLifecycleHandlerTests
{
    private readonly FakeNetworkScanService _scan = new();
    private readonly Mock<IAdbService> _adb = new();
    private readonly Mock<INetworkDiscoveryService> _net = new();
    private readonly Mock<IDeviceService> _devices = new();

    private ScanLifecycleHandler CreateHandler() =>
        new(_scan, _adb.Object, _net.Object, _devices.Object);

    [Fact]
    public void Constructor_SubscribesToScanService_AndSeedsPhase()
    {
        _scan.Phase = ScanPhase.Scanning;

        using var handler = CreateHandler();

        Assert.Equal(1, _scan.SubscriberCount);
        Assert.Equal(ScanPhase.Scanning, handler.Phase);
    }

    [Fact]
    public void ScanHitEvent_AppendsToDiscovered_WhenAddressNotDismissed()
    {
        using var handler = CreateHandler();
        var stateChanges = 0;
        handler.OnStateChanged += () => stateChanges++;

        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "192.168.1.10:5555", "serial", "my-device", "", "aa:bb:cc:dd:ee:ff")));

        Assert.Single(handler.Discovered);
        Assert.Equal("192.168.1.10", handler.Discovered[0].Ip);
        Assert.Equal(5555, handler.Discovered[0].Port);
        Assert.Equal("my-device", handler.Discovered[0].ServiceName);
        Assert.Equal("aa:bb:cc:dd:ee:ff", handler.Discovered[0].Mac);
        Assert.Equal(1, stateChanges);
    }

    [Fact]
    public void ScanHitEvent_Skipped_WhenAddressIsDismissed()
    {
        using var handler = CreateHandler();
        // Seed one discovered row, then dismiss it.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "192.168.1.10:5555", "serial", "first", "", null)));
        handler.Dismiss(handler.Discovered[0]);

        // Re-emit the same address.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "192.168.1.10:5555", "serial2", "second", "", null)));

        Assert.Empty(handler.Discovered);
    }

    [Fact]
    public void Dismiss_RemovesFromDiscovered_AndRecordsAddress_AndRaisesStateChanged()
    {
        using var handler = CreateHandler();
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.5:5555", "serial", "foo", "", null)));
        var stateChanges = 0;
        handler.OnStateChanged += () => stateChanges++;

        handler.Dismiss(handler.Discovered[0]);

        Assert.Empty(handler.Discovered);
        Assert.Equal(1, stateChanges);

        // Second hit at same address is skipped — proves DismissedAddresses is populated.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.5:5555", "serial2", "foo2", "", null)));
        Assert.Empty(handler.Discovered);
    }

    [Fact]
    public void ScanProgressEvent_UpdatesLastProgress()
    {
        using var handler = CreateHandler();

        _scan.Emit(new ScanProgressEvent(42, 256, 3));

        Assert.NotNull(handler.LastProgress);
        Assert.Equal(42, handler.LastProgress!.Checked);
        Assert.Equal(256, handler.LastProgress.Total);
        Assert.Equal(3, handler.LastProgress.FoundSoFar);
    }

    [Fact]
    public void ScanErrorEvent_PopulatesConsumableError_OneShot()
    {
        using var handler = CreateHandler();

        _scan.Emit(new ScanErrorEvent("ws-scan connection refused"));

        var first = handler.ConsumeLastError();
        Assert.Equal("ws-scan connection refused", first);

        var second = handler.ConsumeLastError();
        Assert.Null(second);
    }

    [Fact]
    public async Task StartFullScanAsync_ClearsState_AndDelegatesToScanService()
    {
        using var handler = CreateHandler();
        // Seed all three state sets.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "1.1.1.1:5555", "s", "n", "", null)));
        handler.Dismiss(handler.Discovered[0]);
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "2.2.2.2:5555", "s", "n", "", null)));
        Assert.Single(handler.Discovered);

        IReadOnlyList<ParsedSubnet>? capturedSubnets = null;
        _scan.StartScanHook = subnets => { capturedSubnets = subnets; return Task.CompletedTask; };

        var input = new List<ParsedSubnet> { new("192.168.1.0/24", "192.168.1.0/24", 254) };
        await handler.StartFullScanAsync(input);

        Assert.Empty(handler.Discovered);
        Assert.Same(input, capturedSubnets);

        // Dismissed addresses cleared — the original 1.1.1.1:5555 would no longer be skipped.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "1.1.1.1:5555", "s", "n", "", null)));
        Assert.Single(handler.Discovered);
    }

    [Fact]
    public void ReplaceDiscovered_ReplacesList_LeavesOtherStateIntact()
    {
        using var handler = CreateHandler();
        // Seed Discovered + Dismissed via live flow.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.1:5555", "s", "pre", "", null)));
        handler.Dismiss(handler.Discovered[0]);

        var replacement = new[]
        {
            new DiscoveredDevice("fresh-1", "10.0.0.2", 5555, "aa:bb:cc:dd:ee:01"),
            new DiscoveredDevice("fresh-2", "10.0.0.3", 5555, "aa:bb:cc:dd:ee:02"),
        };

        var stateChanges = 0;
        handler.OnStateChanged += () => stateChanges++;

        handler.ReplaceDiscovered(replacement);

        Assert.Equal(2, handler.Discovered.Count);
        Assert.Equal("fresh-1", handler.Discovered[0].ServiceName);
        Assert.Equal(1, stateChanges);

        // Dismissed set preserved — re-emitting the previously dismissed address is still skipped.
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.1:5555", "s", "after", "", null)));
        Assert.Equal(2, handler.Discovered.Count);
    }

    [Fact]
    public void ReplaceDiscovered_InputDerivedFromDiscovered_PreservesFilteredItems()
    {
        // Regression test for a lazy-enumeration aliasing bug caught in T10 manual QA.
        // Before the fix, ReplaceDiscovered cleared _discovered BEFORE enumerating the
        // input. Callers that passed a lazy sequence derived from Handler.Discovered
        // (e.g., Handler.Discovered.Where(...)) ended up with an empty list because
        // the Where clause referenced _discovered, which was already empty at enumeration.
        using var handler = CreateHandler();
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.1:5555", "s", "a", "", "aa-aa-aa-aa-aa-aa")));
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.2:5555", "s", "b", "", "bb-bb-bb-bb-bb-bb")));
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "10.0.0.3:5555", "s", "c", "", "cc-cc-cc-cc-cc-cc")));

        Assert.Equal(3, handler.Discovered.Count);

        // Filter out the middle one — input is LAZY and derived from handler.Discovered.
        handler.ReplaceDiscovered(handler.Discovered.Where(d => d.Mac != "bb-bb-bb-bb-bb-bb"));

        Assert.Equal(2, handler.Discovered.Count);
        Assert.Equal("a", handler.Discovered[0].ServiceName);
        Assert.Equal("c", handler.Discovered[1].ServiceName);
    }

    [Fact]
    public async Task ScanComplete_EnrichesNullMacFromArp()
    {
        using var handler = CreateHandler();
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "192.168.1.50:5555", "s", "target", "", null)));

        _net.Setup(n => n.GetArpTableAsync(default(CancellationToken)))
            .ReturnsAsync(new[] { new ArpEntry("192.168.1.50", "aa:bb:cc:dd:ee:50", "dynamic") });
        _adb.Setup(a => a.GetConnectedDevicesAsync(default(CancellationToken))).ReturnsAsync(Array.Empty<string>());
        _devices.Setup(d => d.GetAllDevicesAsync()).ReturnsAsync(Array.Empty<Device>());

        var enriched = Until(handler, () => handler.Discovered.Any(d => d.Mac is not null));
        _scan.Emit(new ScanCompleteEvent(1));
        await enriched;

        Assert.Single(handler.Discovered);
        Assert.Equal("aa:bb:cc:dd:ee:50", handler.Discovered[0].Mac);
    }

    [Fact]
    public async Task ScanComplete_AppendsAdbMergeRows()
    {
        using var handler = CreateHandler();
        _adb.Setup(a => a.GetConnectedDevicesAsync(default(CancellationToken)))
            .ReturnsAsync(new[] { "192.168.1.100:5555", "192.168.1.101:5555" });
        _net.Setup(n => n.GetArpTableAsync(default(CancellationToken)))
            .ReturnsAsync(new[]
            {
                new ArpEntry("192.168.1.100", "aa:bb:cc:dd:ee:01", "dynamic"),
                new ArpEntry("192.168.1.101", "aa:bb:cc:dd:ee:02", "dynamic"),
            });
        _devices.Setup(d => d.GetAllDevicesAsync()).ReturnsAsync(Array.Empty<Device>());

        var appended = Until(handler, () => handler.Discovered.Count > 0);
        _scan.Emit(new ScanCompleteEvent(0));
        await appended;

        Assert.Equal(2, handler.Discovered.Count);
        Assert.All(handler.Discovered, d => Assert.Equal("adb", d.Source));
    }

    [Fact]
    public async Task ScanComplete_AdbMergeRow_Dismissed_DuringArpWindow_IsSkipped()
    {
        using var handler = CreateHandler();
        _adb.Setup(a => a.GetConnectedDevicesAsync(default(CancellationToken)))
            .ReturnsAsync(new[] { "192.168.1.200:5555" });
        _devices.Setup(d => d.GetAllDevicesAsync()).ReturnsAsync(Array.Empty<Device>());

        // Gate the ARP call so we can dismiss in between.
        var arpTcs = new TaskCompletionSource<IReadOnlyList<ArpEntry>>();
        _net.Setup(n => n.GetArpTableAsync(default(CancellationToken))).Returns(arpTcs.Task);

        _scan.Emit(new ScanCompleteEvent(0));
        // Handler is now awaiting ARP. User dismisses the adb-merge candidate.
        handler.Dismiss(new DiscoveredDevice("", "192.168.1.200", 5555, null));
        // From here on the next change is the end of the scan's work.
        var ended = Until(handler, () => true);
        // Release ARP; adb-merge should re-filter against the freshly updated
        // _dismissedAddresses before appending.
        arpTcs.SetResult(new[] { new ArpEntry("192.168.1.200", "aa:bb:cc:dd:ee:99", "dynamic") });
        await ended;

        Assert.Empty(handler.Discovered);
    }

    [Fact]
    public void Dispose_Unsubscribes()
    {
        var handler = CreateHandler();
        Assert.Equal(1, _scan.SubscriberCount);

        handler.Dispose();

        Assert.Equal(0, _scan.SubscriberCount);
    }

    [Fact]
    public void DismissedAddresses_ExposesDismissedSet_ReadOnly()
    {
        using var handler = CreateHandler();
        _scan.Emit(new ScanHitEvent(new ScanHit(
            DiscoverySource.Mdns, "192.168.1.42:5555", "s", "foo", "", null)));

        Assert.Empty(handler.DismissedAddresses);

        handler.Dismiss(handler.Discovered[0]);

        Assert.Single(handler.DismissedAddresses);
        Assert.Contains("192.168.1.42:5555", handler.DismissedAddresses);
    }

    /// <summary>Ends with the first change after this call that brings it about. The handler works on after
    /// ScanComplete, so a test asks for this before it emits.</summary>
    private static Task Until(ScanLifecycleHandler handler, Func<bool> there)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.OnStateChanged += () => { if (there()) arrived.TrySetResult(); };
        return AsyncSignal.ArrivesAsync(arrived.Task);
    }
}
