using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>The network address that a request counts for, in every limit of requests for one address.</summary>
internal static class RequestAddress
{
    internal static string Of(HttpContext context) => Counted(context.Connection.RemoteIpAddress);

    /// <summary>
    /// What is counted for an address. An IPv6 address counts as its network, the first 64 bits: the smallest network a
    /// connection gets, whose owner could take a new address for each request. Some connections get more than one.
    /// </summary>
    internal static string Counted(IPAddress? address)
    {
        if (address is null)
            return "unknown";

        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4().ToString();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        var network = address.GetAddressBytes();

        network.AsSpan(8).Clear();

        return $"{new IPAddress(network)}/64";
    }
}
