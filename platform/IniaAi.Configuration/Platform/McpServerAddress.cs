using System.Net;
using System.Net.Sockets;

namespace IniaAi.Configuration.Platform;

/// <summary>
/// Which address the agent runtime may reach the platform's MCP server at. Any host over https.
/// Plain http only for an address that never leaves the deployment's own network: loopback
/// (<c>localhost</c>, <c>127.0.0.0/8</c>, <c>::1</c>), a host name with no dot such as <c>api</c>
/// (a container name), a cluster-internal service name ending <c>.svc</c>, <c>.svc.cluster.local</c>
/// or <c>.cluster.local</c>, a private IP literal (RFC 1918, or an IPv6 unique local address), and
/// exactly <c>host.docker.internal</c>, the name Docker gives the machine it runs on, which a runtime
/// in Docker uses to reach a platform run outside Docker in development. Like loopback, traffic to it
/// never leaves the machine. Only that exact name: <c>foo.host.docker.internal</c> stays refused.
/// Never to a name with an internationalised (<c>xn--</c>) label or an IPv4-mapped IPv6 address.
/// The runtime's <c>parseMcpServerUrl</c> applies the same rule, so the two refuse the same addresses.
/// </summary>
public static class McpServerAddress
{
    private const string LOCALHOST = "localhost";

    private const string DOCKER_HOST_MACHINE = "host.docker.internal";

    /// <summary>An internationalised name in punycode, which can look like a container name.</summary>
    private const string PUNYCODE_LABEL_PREFIX = "xn--";

    private static readonly string[] _clusterSuffixes = [".svc", ".svc.cluster.local", ".cluster.local"];

    /// <summary>True when <paramref name="address"/> is an absolute http(s) address the rule allows.</summary>
    public static bool IsAllowed(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (parsed.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return parsed.Scheme == Uri.UriSchemeHttp && IsPrivateHost(parsed);
    }

    private static bool IsPrivateHost(Uri address)
    {
        if (address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            return IPAddress.TryParse(address.IdnHost, out IPAddress? ip) && IsPrivateIp(ip);
        }

        string host = address.IdnHost.ToLowerInvariant();
        if (host.Length == 0 || host.Split('.').Any(static label => label.StartsWith(PUNYCODE_LABEL_PREFIX, StringComparison.Ordinal)))
        {
            return false;
        }

        return host == LOCALHOST
            || host == DOCKER_HOST_MACHINE
            || !host.Contains('.', StringComparison.Ordinal)
            || _clusterSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.Ordinal) && host.Length > suffix.Length);
    }

    private static bool IsPrivateIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            return false;
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte first = ip.GetAddressBytes()[0];
            return (first & 0xFE) == 0xFC;
        }

        byte[] bytes = ip.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }
}
