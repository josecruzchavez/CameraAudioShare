using System.Net;
using System.Net.NetworkInformation;

namespace ShareCameraAudioSender;

internal sealed record LocalInterfaceAddress(
    string InterfaceName,
    string InterfaceType,
    IPAddress Address);

internal sealed record ReceiverConnectionCandidate(
    ReceiverEndpoint Endpoint,
    LocalInterfaceAddress LocalInterface);

internal static class LocalNetworkInterfaceSelector
{
    public static IReadOnlyList<LocalInterfaceAddress> GetAvailableAddresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(networkInterface => networkInterface.OperationalStatus == OperationalStatus.Up)
            .SelectMany(networkInterface =>
            {
                var interfaceType = GetInterfaceType(networkInterface);
                if (interfaceType is null)
                {
                    return Enumerable.Empty<LocalInterfaceAddress>();
                }

                return networkInterface.GetIPProperties().UnicastAddresses
                    .Select(unicastAddress => unicastAddress.Address)
                    .Where(address =>
                        address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(address))
                    .Select(address => new LocalInterfaceAddress(
                        networkInterface.Name,
                        interfaceType,
                        address));
            })
            .OrderBy(localInterface => localInterface.InterfaceType == "Ethernet" ? 0 : 1)
            .ThenBy(localInterface => localInterface.InterfaceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(localInterface => localInterface.Address.ToString(), StringComparer.Ordinal)
            .ToArray();
    }

    private static string? GetInterfaceType(NetworkInterface networkInterface)
    {
        if (networkInterface.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
        {
            return "Wi-Fi";
        }

        return networkInterface.NetworkInterfaceType.ToString().Contains(
            "Ethernet",
            StringComparison.OrdinalIgnoreCase)
                ? "Ethernet"
                : null;
    }
}
