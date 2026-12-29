using ControlMenu.Data.Entities;

namespace ControlMenu.Services.Network;

public static class DeviceAddress
{
    /// <summary>
    /// The device's known address, or the one the network has for its MAC, which is stored then. Null if there
    /// is none. A device added by hand has only its MAC at first.
    /// </summary>
    public static async Task<string?> EnsureAsync(Device device, INetworkDiscoveryService net, IDeviceService devices)
    {
        if (device.LastKnownIp is null && !string.IsNullOrEmpty(device.MacAddress)
            && await net.ResolveIpFromMacAsync(device.MacAddress) is { } ip)
        {
            device.LastKnownIp = ip;
            await devices.UpdateLastSeenAsync(device.Id, ip);
        }
        return device.LastKnownIp;
    }
}
