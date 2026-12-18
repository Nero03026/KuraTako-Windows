using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace KuraTako.Core.Networking;

/// <summary>Finds which process owns a listening TCP port (Windows: <c>GetExtendedTcpTable</c>). Implemented outside Core.</summary>
public interface IPortOwnerLookup
{
    /// <summary>A readable owner such as <c>mysqld.exe (PID 1234)</c>, or null if unknown.</summary>
    string? DescribeListener(int port);
}

public static class PortScanner
{
    public const int MinPort = 1025;
    public const int MaxPort = 65535;

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;

    /// <summary>
    /// True if nothing listens on <paramref name="port"/> on any local address. Checks the system listener
    /// table first: on Windows a bind to 127.0.0.1 can succeed while another program listens on 0.0.0.0.
    /// </summary>
    public static bool IsPortAvailable(int port)
    {
        if (port is < 1 or > MaxPort) return false;
        try
        {
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port)) return false;
        }
        catch (Exception e) when (e is PlatformNotSupportedException or NetworkInformationException) { }

        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (OperatingSystem.IsWindows()) socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>True if something accepts TCP connections on 127.0.0.1:<paramref name="port"/>.</summary>
    public static async Task<bool> IsTcpPortOpenAsync(int port, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (port is < 1 or > MaxPort) return false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(500));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// First port from <paramref name="preferred"/> upwards (wrapping to <see cref="MinPort"/>) that is not
    /// reserved by another instance and is free on this machine; <paramref name="preferred"/> if none is.
    /// </summary>
    public static int NextAvailablePort(int preferred, IReadOnlySet<int> reserved, Func<int, bool>? isAvailable = null)
    {
        isAvailable ??= IsPortAvailable;
        var start = Math.Clamp(preferred, MinPort, MaxPort);
        for (var p = start; p <= MaxPort; p++)
            if (!reserved.Contains(p) && isAvailable(p)) return p;
        for (var p = MinPort; p < start; p++)
            if (!reserved.Contains(p) && isAvailable(p)) return p;
        return start;
    }
}
