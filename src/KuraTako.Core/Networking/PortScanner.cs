using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace KuraTako.Core.Networking;

public interface IPortOwnerLookup
{
    string? DescribeListener(int port);
}

public static class PortScanner
{
    public const int MinPort = 1025;
    public const int MaxPort = 65535;

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;

    public static bool IsPortAvailable(int port) =>
        port is >= 1 and <= MaxPort && !GetActiveListenerPorts().Contains(port) && CanBindLoopback(port);

    public static async Task<bool> IsTcpPortOpenAsync(int port, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (port is < 1 or > MaxPort) return false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(500));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        try { await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
    }

    public static int NextAvailablePort(int preferred, IReadOnlySet<int> reserved, Func<int, bool>? isAvailable = null)
    {
        var start = Math.Clamp(preferred, MinPort, MaxPort);
        HashSet<int>? active = isAvailable is null ? GetActiveListenerPorts() : null;
        bool Free(int p) => !reserved.Contains(p) && (isAvailable?.Invoke(p) ?? (!active!.Contains(p) && CanBindLoopback(p)));
        for (var p = start; p <= MaxPort; p++) if (Free(p)) return p;
        for (var p = MinPort; p < start; p++) if (Free(p)) return p;
        return start;
    }

    private static HashSet<int> GetActiveListenerPorts()
    {
        var set = new HashSet<int>();
        try { foreach (var ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()) set.Add(ep.Port); }
        catch (Exception e) when (e is PlatformNotSupportedException or NetworkInformationException) { }
        return set;
    }

    private static bool CanBindLoopback(int port)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (OperatingSystem.IsWindows()) socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException) { return false; }
    }
}
