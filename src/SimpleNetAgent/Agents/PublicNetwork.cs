using System.Net;
using System.Net.Sockets;

namespace SimpleNetAgent.Agents;

/// <summary>
/// HTTP access for addresses chosen by a model. It refuses this computer, containers and the local network,
/// because a web page could otherwise talk an agent into reading internal services.
/// </summary>
public static class PublicNetwork
{
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, // A proxy would connect for us, past the check below.
            UseCookies = false,
            MaxAutomaticRedirections = 5,
            // Checking the address actually connected to also covers redirects and names that change their answer.
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
                if (addresses.Length == 0 || !addresses.All(IsPublic))
                    throw new HttpRequestException("That address is not on the public internet.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SimpleNetAgent/1.0");
        return client;
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (b[0] & 0xE0) == 0x20                              // 2000::/3 is the public range...
                && !(b[0] == 0x20 && b[1] == 0x02)                    // ...minus 6to4 and Teredo, which wrap IPv4,
                && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0)
                && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8); // and documentation.
        return b switch
        {
            [0 or 10 or 127, ..] => false,
            [100, >= 64 and <= 127, ..] => false,
            [169, 254, ..] => false,
            [172, >= 16 and <= 31, ..] => false,
            [192, 168, ..] => false,
            [192, 0, 0 or 2, _] => false,
            [198, 18 or 19, ..] => false,
            [198, 51, 100, _] => false,
            [203, 0, 113, _] => false,
            [>= 224, ..] => false,
            _ => true,
        };
    }
}
