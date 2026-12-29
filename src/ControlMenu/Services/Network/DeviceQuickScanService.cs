using ControlMenu.Data.Entities;
using ControlMenu.Modules.AndroidDevices.Services;

namespace ControlMenu.Services.Network;

/// <summary>
/// Shared mDNS + ARP merge pipeline. Extracted from
/// <c>Settings/DeviceManagement.QuickRefresh</c> so the Home page's Scan Android
/// button can reuse the same merge semantics. Both call sites end up with hits
/// in <see cref="IScanLifecycleHandler.Discovered"/>.
/// </summary>
public sealed class DeviceQuickScanService : IDeviceQuickScanService
{
    private readonly IAdbService _adb;
    private readonly INetworkDiscoveryService _net;
    private readonly IScanLifecycleHandler _handler;
    private readonly IDeviceService _devices;

    public DeviceQuickScanService(
        IAdbService adb,
        INetworkDiscoveryService net,
        IScanLifecycleHandler handler,
        IDeviceService devices)
    {
        _adb = adb;
        _net = net;
        _handler = handler;
        _devices = devices;
    }

    public async Task<DeviceQuickScanResult> RunMdnsAndMergeAsync(
        IReadOnlyList<Device> registered,
        CancellationToken ct = default)
    {
        // 1. Query mDNS — each hit gives us IP + advertised ADB port + service name.
        var mdnsResults = await _adb.ScanMdnsAsync(ct);

        // 2. Build IP->MAC map from ARP. If any mDNS IPs aren't in ARP yet, ping them
        //    in parallel to force the OS to resolve them, then re-read ARP.
        var arpMap = await BuildArpMapAsync(ct);
        var missing = mdnsResults.Where(m => !arpMap.ContainsKey(m.IpAddress)).Select(m => m.IpAddress).ToList();
        if (missing.Count > 0)
        {
            await Task.WhenAll(missing.Select(ip => _net.PingAsync(ip, ct)));
            arpMap = await BuildArpMapAsync(ct);
        }

        // 3. Walk the mDNS hits. Registered devices: update IP/port in-place (no
        //    Discovered entry). Unregistered devices: merge into the panel
        //    (preserving non-mDNS entries from a prior Full Scan, respecting dismissed).
        //    A lookup, because the same device can be registered twice; each entry is updated.
        var devicesByMac = registered.ToLookup(d => d.MacAddress, StringComparer.OrdinalIgnoreCase);

        var merged = new List<DiscoveredDevice>(_handler.Discovered);
        var mergedKeys = new HashSet<string>(
            merged.Select(d => ScanMergeHelper.AddressKey(d.Ip, d.Port)),
            StringComparer.OrdinalIgnoreCase);

        var coveredRegistered = new HashSet<Guid>();
        int updated = 0;
        int portUpdated = 0;
        var newKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mdnsResults)
        {
            var mac = arpMap.TryGetValue(m.IpAddress, out var x) ? x : null;
            if (mac is not null && devicesByMac.Contains(mac))
            {
                foreach (var registeredDevice in devicesByMac[mac])
                {
                    if (!coveredRegistered.Add(registeredDevice.Id)) continue;
                    updated++;

                    // A device can advertise more than one port. The saved one stays if it is among them.
                    var hit = mdnsResults.FirstOrDefault(h => h.Port == registeredDevice.AdbPort
                        && arpMap.TryGetValue(h.IpAddress, out var other)
                        && string.Equals(other, mac, StringComparison.OrdinalIgnoreCase)) ?? m;
                    // The port first: UpdateDeviceAsync saves the whole copy, its old address too.
                    if (registeredDevice.AdbPort != hit.Port)
                    {
                        registeredDevice.AdbPort = hit.Port;
                        await _devices.UpdateDeviceAsync(registeredDevice);
                        portUpdated++;
                    }
                    await _devices.UpdateLastSeenAsync(registeredDevice.Id, hit.IpAddress);
                    registeredDevice.LastKnownIp = hit.IpAddress; // read again in step 5
                }
                continue;
            }

            var key = ScanMergeHelper.AddressKey(m.IpAddress, m.Port);

            if (_handler.DismissedAddresses.Contains(key))
                continue;

            if (mergedKeys.Contains(key))
                continue;

            merged.Add(new DiscoveredDevice(m.ServiceName, m.IpAddress, m.Port, mac, Source: "mdns"));
            mergedKeys.Add(key);
            newKeys.Add(key);
        }

        // 4. For registered devices not seen via mDNS, fall back to ARP-only IP refresh.
        foreach (var device in registered.Where(d => !coveredRegistered.Contains(d.Id)))
        {
            var ip = await _net.ResolveIpFromMacAsync(device.MacAddress, ct);
            if (ip is not null)
            {
                await _devices.UpdateLastSeenAsync(device.Id, ip);
                device.LastKnownIp = ip;
                updated++;
            }
        }

        // 5. Drop any carried-over Discovered rows whose device is now registered. The seed list
        //    (_handler.Discovered) is never re-checked against the registered set as we merge, so
        //    without this a device registered after a prior scan resurfaces as a ghost here.
        var registeredMacs = devicesByMac.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var registeredIps = registered
            .Where(d => !string.IsNullOrEmpty(d.LastKnownIp))
            .Select(d => d.LastKnownIp!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        merged = merged
            .Where(d => !ScanMergeHelper.MatchesRegistered(d, registeredMacs, arpMap, registeredIps))
            .ToList();

        _handler.ReplaceDiscovered(merged);

        // Only what is left after step 5: a registered device that ARP does not know is no new one.
        var newOnes = merged.Count(d => newKeys.Contains(ScanMergeHelper.AddressKey(d.Ip, d.Port)));
        return new DeviceQuickScanResult(updated, portUpdated, newOnes);
    }

    private async Task<Dictionary<string, string>> BuildArpMapAsync(CancellationToken ct)
    {
        var entries = await _net.GetArpTableAsync(ct);
        return entries
            .GroupBy(e => e.IpAddress)
            .ToDictionary(g => g.Key, g => g.First().MacAddress, StringComparer.OrdinalIgnoreCase);
    }
}
