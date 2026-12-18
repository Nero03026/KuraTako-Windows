using System.Diagnostics;
using System.Runtime.InteropServices;
using KuraTako.Core.Networking;

namespace KuraTako.App.Platform;

/// <summary>Port → owning process via <c>GetExtendedTcpTable</c> (the Windows counterpart of macOS's lsof / libproc).</summary>
public sealed class WindowsPortOwnerLookup : IPortOwnerLookup
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const uint NoError = 0;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort,
        int addressFamily, int tableClass, uint reserved);

    public string? DescribeListener(int port)
    {
        var pid = FindListenerPid(port, AfInet, rowSize: 24, localPortOffset: 8, pidOffset: 20)
               ?? FindListenerPid(port, AfInet6, rowSize: 56, localPortOffset: 20, pidOffset: 52);
        if (pid is null) return null;
        try
        {
            using var process = Process.GetProcessById(pid.Value);
            return $"{process.ProcessName}.exe (PID {pid})";
        }
        catch (ArgumentException)
        {
            return $"PID {pid}";
        }
    }

    /// <summary>Row layouts: MIB_TCPROW_OWNER_PID (24 bytes) and MIB_TCP6ROW_OWNER_PID (56 bytes).</summary>
    private static int? FindListenerPid(int port, int family, int rowSize, int localPortOffset, int pidOffset)
    {
        var size = 0;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
        if (result != ErrorInsufficientBuffer || size <= 0) return null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0);
                if (result == ErrorInsufficientBuffer) continue; // table grew between calls
                if (result != NoError) return null;

                var count = Marshal.ReadInt32(buffer);
                for (var i = 0; i < count; i++)
                {
                    var row = buffer + 4 + i * rowSize;
                    var raw = (uint)Marshal.ReadInt32(row + localPortOffset);
                    var rowPort = (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)); // network byte order
                    if (rowPort == port) return Marshal.ReadInt32(row + pidOffset);
                }
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return null;
    }
}
