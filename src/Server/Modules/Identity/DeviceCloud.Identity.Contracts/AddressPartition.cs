using System.Net;
using System.Net.Sockets;

namespace DeviceCloud.Identity.Contracts;

/// <summary>How the limits by source address partition (identity.md 9, Q35): an IPv4 address whole, an IPv6 one by its /64.</summary>
public static class AddressPartition
{
    public static string Of(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString() + "/64";
    }
}
