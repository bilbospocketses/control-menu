using ControlMenu.Data.Entities;
using ControlMenu.Modules.AndroidDevices.Services;
using ControlMenu.Services;
using ControlMenu.Services.Network;
using ControlMenu.Tests.Data;
using ControlMenu.Tests.Services.Fakes;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlMenu.Tests.Services;

public class DeviceQuickScanServiceTests
{
    private readonly Mock<IAdbService> _adb = new();
    private readonly Mock<INetworkDiscoveryService> _net = new();
    private readonly Mock<IDeviceService> _devices = new();
    private readonly TestHandler _handler = new();

    private DeviceQuickScanService Create() =>
        new(_adb.Object, _net.Object, _handler, _devices.Object);

    [Fact]
    public async Task NewDevice_GetsAppendedToDiscovered_AndCountedAsNew()
    {
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>
            {
                new("adb-X._adb-tls-connect._tcp", "192.168.1.50", 5555),
            });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>
            {
                new("192.168.1.50", "AA:BB:CC:DD:EE:FF", "dynamic"),
            });

        var svc = Create();
        var result = await svc.RunMdnsAndMergeAsync(new List<Device>());

        Assert.Equal(1, result.NewOnNetwork);
        Assert.Equal(0, result.RegisteredFound);
        Assert.Equal(0, result.PortsUpdated);
        Assert.Single(_handler.Discovered);
        Assert.Equal("192.168.1.50", _handler.Discovered[0].Ip);
        Assert.Equal(5555, _handler.Discovered[0].Port);
        Assert.Equal("AA:BB:CC:DD:EE:FF", _handler.Discovered[0].Mac);
        Assert.Equal("mdns", _handler.Discovered[0].Source);
    }

    [Fact]
    public async Task RegisteredDevice_DoesNotAppearInDiscovered_AndUpdatesLastSeen()
    {
        var deviceId = Guid.NewGuid();
        var registered = new Device
        {
            Id = deviceId,
            Name = "phone",
            MacAddress = "AA:BB:CC:DD:EE:01",
            ModuleId = "android-devices",
            AdbPort = 5555,
        };
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>
            {
                new("svc", "10.0.0.5", 5555),
            });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>
            {
                new("10.0.0.5", "AA:BB:CC:DD:EE:01", "dynamic"),
            });

        var svc = Create();
        var result = await svc.RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.Equal(1, result.RegisteredFound);
        Assert.Equal(0, result.NewOnNetwork);
        Assert.Empty(_handler.Discovered);
        _devices.Verify(d => d.UpdateLastSeenAsync(deviceId, "10.0.0.5"), Times.Once);
    }

    [Fact]
    public async Task PortChange_OnRegisteredDevice_BumpsPortUpdatedCount()
    {
        var registered = new Device
        {
            Id = Guid.NewGuid(),
            Name = "phone",
            MacAddress = "AA:BB:CC:DD:EE:02",
            ModuleId = "android-devices",
            AdbPort = 5555,
        };
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>
            {
                new("svc", "10.0.0.6", 5556),
            });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>
            {
                new("10.0.0.6", "AA:BB:CC:DD:EE:02", "dynamic"),
            });

        var svc = Create();
        var result = await svc.RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.Equal(1, result.PortsUpdated);
        Assert.Equal(5556, registered.AdbPort);
        _devices.Verify(d => d.UpdateDeviceAsync(registered), Times.Once);
    }

    [Fact]
    public async Task TwoEntriesWithOneMac_BothGetAddressAndPort()
    {
        Device Entry(string name, string mac) => new()
        {
            Id = Guid.NewGuid(), Name = name, MacAddress = mac, ModuleId = "android-devices", AdbPort = 5555,
        };
        var first = Entry("phone", "aa-bb-cc-dd-ee-02");
        var second = Entry("the same phone", "AA-BB-CC-DD-EE-02");
        var away = new[] { Entry("tablet", "aa-bb-cc-dd-ee-03"), Entry("the same tablet", "aa-bb-cc-dd-ee-03") };
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice> { new("svc", "10.0.0.6", 5556) });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry> { new("10.0.0.6", "aa-bb-cc-dd-ee-02", "dynamic") });

        var result = await Create().RunMdnsAndMergeAsync(new List<Device> { first, second, away[0], away[1] });

        Assert.Equal(new DeviceQuickScanResult(2, 2, 0), result);
        Assert.Empty(_handler.Discovered);
        foreach (var device in new[] { first, second })
        {
            Assert.Equal(5556, device.AdbPort);
            _devices.Verify(d => d.UpdateLastSeenAsync(device.Id, "10.0.0.6"), Times.Once);
            _devices.Verify(d => d.UpdateDeviceAsync(device), Times.Once);
        }
        Assert.All(away, d => Assert.Equal(5555, d.AdbPort));
        _devices.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddressAndPortChanged_BothAreSaved()
    {
        // The real service: saving the port saves the whole copy, the address in it too.
        using var database = TestDbContextFactory.CreateFactory();
        var time = new FakeTimeProvider();
        var devices = new DeviceService(database, new FakeDeviceChangeNotifier(), time);
        await devices.AddDeviceAsync(new Device
        {
            Id = Guid.NewGuid(), Name = "phone", MacAddress = "aa-bb-cc-dd-ee-02", ModuleId = "android-devices",
            AdbPort = 5555, LastKnownIp = "10.0.0.5", LastSeen = time.GetUtcNow().UtcDateTime,
        });
        var registered = await devices.GetAllDevicesAsync();
        time.Advance(TimeSpan.FromDays(1));
        // Something else has the old address now, so its row stays.
        _handler.SeedDiscovered(new DiscoveredDevice("other", "10.0.0.5", 5555, null, "tcp"));
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice> { new("svc", "10.0.0.6", 5556) });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry> { new("10.0.0.6", "aa-bb-cc-dd-ee-02", "dynamic") });

        var result = await new DeviceQuickScanService(_adb.Object, _net.Object, _handler, devices)
            .RunMdnsAndMergeAsync(registered);

        var saved = Assert.Single(await devices.GetAllDevicesAsync());
        Assert.Equal(
            ("10.0.0.6", 5556, (DateTime?)time.GetUtcNow().UtcDateTime),
            (saved.LastKnownIp, saved.AdbPort, saved.LastSeen));
        Assert.Equal(new DeviceQuickScanResult(1, 1, 0), result);
        Assert.Equal("other", Assert.Single(_handler.Discovered).ServiceName);
    }

    [Fact]
    public async Task OneDeviceFoundTwice_CountsOnce()
    {
        var registered = new Device
        {
            Id = Guid.NewGuid(), Name = "phone", MacAddress = "aa-bb-cc-dd-ee-02", ModuleId = "android-devices", AdbPort = 5555,
        };
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice> { new("svc", "10.0.0.6", 5555), new("svc-2", "10.0.0.6", 5555) });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry> { new("10.0.0.6", "aa-bb-cc-dd-ee-02", "dynamic") });

        var result = await Create().RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.Equal(new DeviceQuickScanResult(1, 0, 0), result);
        Assert.Empty(_handler.Discovered);
    }

    private static Device Phone(int port = 5555) => new()
    {
        Id = Guid.NewGuid(), Name = "phone", MacAddress = "aa-bb-cc-dd-ee-02", ModuleId = "android-devices", AdbPort = port, LastKnownIp = "10.0.0.5",
    };

    private void Network((string Ip, string Mac)[] arp, params (string Ip, int Port)[] advertised)
    {
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)arp.Select(a => new ArpEntry(a.Ip, a.Mac, "dynamic")).ToList());
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(advertised.Select(a => new MdnsAdbDevice("svc", a.Ip, a.Port)).ToList());
    }

    [Theory]
    [InlineData(5555, 0)]  // its port is one of the two: it stays
    [InlineData(4444, 1)]  // it is neither: the first one is taken
    public async Task OneDeviceWithTwoPorts_KeepsOne_OnASecondScanToo(int saved, int changed)
    {
        var phone = Phone(saved);
        Network([("10.0.0.5", "aa-bb-cc-dd-ee-02")], ("10.0.0.5", 5555), ("10.0.0.5", 37123));

        var first = await Create().RunMdnsAndMergeAsync([phone]);
        var second = await Create().RunMdnsAndMergeAsync([phone]);

        Assert.Equal((new DeviceQuickScanResult(1, changed, 0), new DeviceQuickScanResult(1, 0, 0)), (first, second));
        Assert.Equal(5555, phone.AdbPort);
        _devices.Verify(d => d.UpdateDeviceAsync(phone), Times.Exactly(changed));
    }

    [Fact]
    public async Task ANewDevice_AtTheOldAddressOfOneThatIsAway_IsListed()
    {
        Network([("10.0.0.5", "aa-bb-cc-dd-ee-99")], ("10.0.0.5", 5555));

        var result = await Create().RunMdnsAndMergeAsync([Phone()]);

        Assert.Equal(new DeviceQuickScanResult(0, 0, 1), result);
        Assert.Equal("aa-bb-cc-dd-ee-99", Assert.Single(_handler.Discovered).Mac);
    }

    [Fact]
    public async Task ACarriedOverRow_WithAnotherMacThanTheRegisteredOne_StaysAtItsAddress()
    {
        _handler.SeedDiscovered(new DiscoveredDevice("other", "10.0.0.5", 5555, "aa-bb-cc-dd-ee-99", "tcp"));
        Network([]);

        await Create().RunMdnsAndMergeAsync([Phone()]);

        Assert.Equal("other", Assert.Single(_handler.Discovered).ServiceName);
    }

    [Fact]
    public async Task ARegisteredDeviceWithoutAnArpRow_IsNeitherListedNorCountedAsNew()
    {
        Network([], ("10.0.0.5", 5555));

        var result = await Create().RunMdnsAndMergeAsync([Phone()]);

        Assert.Equal(0, result.NewOnNetwork);
        Assert.Empty(_handler.Discovered);
    }

    [Fact]
    public async Task CarryOverDiscovered_AtTheNewAddressOfARegisteredDevice_IsDropped()
    {
        // Not seen via mDNS: the new address comes from the MAC, and the row there is this device.
        var registered = new Device
        {
            Id = Guid.NewGuid(), Name = "phone", MacAddress = "aa-bb-cc-dd-ee-03", ModuleId = "android-devices",
            AdbPort = 5555, LastKnownIp = "10.0.0.5",
        };
        _handler.SeedDiscovered(new DiscoveredDevice("ghost", "10.0.0.6", 5555, null, "tcp"));
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>());
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());
        _net.Setup(n => n.ResolveIpFromMacAsync("aa-bb-cc-dd-ee-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync("10.0.0.6");

        await Create().RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.Empty(_handler.Discovered);
    }

    [Fact]
    public async Task DismissedAddress_IsSkipped()
    {
        _handler.DismissedAddressesSet.Add("192.168.1.99:5555");
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>
            {
                new("svc", "192.168.1.99", 5555),
            });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());

        var svc = Create();
        var result = await svc.RunMdnsAndMergeAsync(new List<Device>());

        Assert.Equal(0, result.NewOnNetwork);
        Assert.Empty(_handler.Discovered);
    }

    [Fact]
    public async Task MissingFromArp_TriggersPing_AndRereadsArp()
    {
        var arpCalls = 0;
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>
            {
                new("svc", "10.0.0.10", 5555),
            });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                arpCalls++;
                if (arpCalls == 1)
                    return new List<ArpEntry>(); // empty initially
                return new List<ArpEntry> { new("10.0.0.10", "AA:BB:CC:DD:EE:99", "dynamic") };
            });
        _net.Setup(n => n.PingAsync("10.0.0.10", It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var svc = Create();
        var result = await svc.RunMdnsAndMergeAsync(new List<Device>());

        _net.Verify(n => n.PingAsync("10.0.0.10", It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(2, arpCalls);
        Assert.Equal(1, result.NewOnNetwork);
        Assert.Equal("AA:BB:CC:DD:EE:99", _handler.Discovered[0].Mac);
    }

    [Fact]
    public async Task RegisteredDeviceMissingFromMdns_FallsBackToArpRefresh()
    {
        var deviceId = Guid.NewGuid();
        var registered = new Device
        {
            Id = deviceId,
            Name = "phone",
            MacAddress = "AA:BB:CC:DD:EE:03",
            ModuleId = "android-devices",
            AdbPort = 5555,
        };
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>());
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());
        _net.Setup(n => n.ResolveIpFromMacAsync("AA:BB:CC:DD:EE:03", It.IsAny<CancellationToken>()))
            .ReturnsAsync("10.0.0.77");

        var svc = Create();
        var result = await svc.RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.Equal(1, result.RegisteredFound);
        _devices.Verify(d => d.UpdateLastSeenAsync(deviceId, "10.0.0.77"), Times.Once);
    }

    [Fact]
    public async Task ExistingDiscoveredEntries_ArePreserved_ThroughReplaceDiscovered()
    {
        _handler.SeedDiscovered(new DiscoveredDevice("prior", "10.0.0.1", 5555, null, "tcp"));
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>
            {
                new("new-svc", "10.0.0.2", 5555),
            });
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());

        var svc = Create();
        await svc.RunMdnsAndMergeAsync(new List<Device>());

        Assert.Equal(2, _handler.Discovered.Count);
        Assert.Contains(_handler.Discovered, d => d.Ip == "10.0.0.1");
        Assert.Contains(_handler.Discovered, d => d.Ip == "10.0.0.2");
    }

    [Fact]
    public async Task CarryOverDiscovered_ForNowRegisteredDevice_DroppedByMac_OnRescan()
    {
        // A device discovered on a prior scan is still sitting in Discovered (e.g. it was added
        // via the form, whose MAC format differed enough that the add-time filter missed it). On
        // the next scan it must NOT survive as a ghost now that a matching device is registered.
        var registered = new Device
        {
            Id = Guid.NewGuid(),
            Name = "phone",
            MacAddress = "AA:BB:CC:DD:EE:10",
            ModuleId = "android-devices",
            AdbPort = 5555,
            LastKnownIp = "10.0.0.50",
        };
        _handler.SeedDiscovered(new DiscoveredDevice("ghost", "10.0.0.50", 5555, "AA:BB:CC:DD:EE:10", "mdns"));

        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>());
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());

        var svc = Create();
        await svc.RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.DoesNotContain(_handler.Discovered, d => d.Mac == "AA:BB:CC:DD:EE:10");
    }

    [Fact]
    public async Task CarryOverDiscovered_ForNowRegisteredDevice_DroppedByIp_WhenMacUnknown_OnRescan()
    {
        // Same scenario, but the carried-over row has no MAC (a TCP-only hit). It must still be
        // recognized as the registered device via its IP matching the device's last-known IP.
        var registered = new Device
        {
            Id = Guid.NewGuid(),
            Name = "phone",
            MacAddress = "AA:BB:CC:DD:EE:11",
            ModuleId = "android-devices",
            AdbPort = 5555,
            LastKnownIp = "10.0.0.51",
        };
        _handler.SeedDiscovered(new DiscoveredDevice("ghost", "10.0.0.51", 5555, null, "tcp"));

        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>());
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());

        var svc = Create();
        await svc.RunMdnsAndMergeAsync(new List<Device> { registered });

        Assert.Empty(_handler.Discovered);
    }

    [Fact]
    public async Task CarryOverDiscovered_ForUnregisteredDevice_IsPreserved_OnRescan()
    {
        // Guard against over-filtering: a carried-over row whose device is NOT registered must
        // survive the merge (only registered-device ghosts get dropped).
        _handler.SeedDiscovered(new DiscoveredDevice("keep", "10.0.0.60", 5555, "AA:BB:CC:DD:EE:60", "mdns"));
        _adb.Setup(a => a.ScanMdnsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MdnsAdbDevice>());
        _net.Setup(n => n.GetArpTableAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ArpEntry>)new List<ArpEntry>());

        var svc = Create();
        await svc.RunMdnsAndMergeAsync(new List<Device>());

        Assert.Single(_handler.Discovered);
        Assert.Equal("10.0.0.60", _handler.Discovered[0].Ip);
    }

    /// <summary>
    /// Minimal in-memory IScanLifecycleHandler stub. The handler interface is
    /// big — we only need Discovered, DismissedAddresses, and ReplaceDiscovered.
    /// </summary>
    private sealed class TestHandler : IScanLifecycleHandler
    {
        private List<DiscoveredDevice> _discovered = new();
        public HashSet<string> DismissedAddressesSet { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<DiscoveredDevice> Discovered => _discovered;
        public IReadOnlySet<string> DismissedAddresses => DismissedAddressesSet;
        public ScanPhase Phase => ScanPhase.Idle;
        public ScanProgressEvent? LastProgress => null;
        public event Action? OnStateChanged;

        public void SeedDiscovered(params DiscoveredDevice[] items) => _discovered.AddRange(items);
        public string? ConsumeLastError() => null;
        public Task StartFullScanAsync(IReadOnlyList<ParsedSubnet> subnets) => Task.CompletedTask;
        public Task CancelScanAsync() => Task.CompletedTask;
        public void Dismiss(DiscoveredDevice d) { }
        public void ReplaceDiscovered(IEnumerable<DiscoveredDevice> devices)
        {
            _discovered = devices.ToList();
            OnStateChanged?.Invoke();
        }
        public void Dispose() { }
    }
}
