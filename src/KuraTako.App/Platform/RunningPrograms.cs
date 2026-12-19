using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KuraTako.Core.Processes;
using Microsoft.Win32.SafeHandles;

namespace KuraTako.App.Platform;

/// <summary>
/// Running programs as Task Manager sees them, found by where their executable really is (QueryFullProcessImageName).
/// Process.MainModule and Get-Process report a program started through a junction by the junction's path, which hid
/// the dev servers run with KuraTako's default PHP and Node.js from the check before Scoop was removed.
/// </summary>
public sealed class WindowsRunningPrograms : IRunningPrograms
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);

    [DllImport("ntdll.dll")]
    private static extern uint NtQueryInformationProcess(SafeProcessHandle process, int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int size, uint flags);

    public IReadOnlyList<RunningProgram> List(Func<string, bool> include)
    {
        List<(int Id, string Image, string? CommandLine)> found = [];
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id is 0 or 4) continue;
                using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
                if (handle.IsInvalid || ImagePath(handle) is not { } image || !include(image)) continue;
                found.Add((process.Id, image, CommandLine(handle)));
            }
        }
        if (found.Count == 0) return [];
        var ports = TcpListeners.ByProcess();
        return found.OrderBy(f => Path.GetFileName(f.Image), StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Id)
            .Select(f => new RunningProgram(f.Id, f.Image, f.CommandLine, ports.GetValueOrDefault(f.Id) ?? []))
            .ToList();
    }

    public string RealPath(string directory)
    {
        // FILE_READ_ATTRIBUTES, any sharing, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS (needed to open a folder).
        using var handle = CreateFileW(directory, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) return directory;
        var buffer = new StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(handle, buffer, buffer.Capacity, 0);
        if (length <= 0 || length >= buffer.Capacity) return directory;
        var path = buffer.ToString();
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
             : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
             : path;
    }

    public IReadOnlyList<RunningProgram> End(IReadOnlyList<RunningProgram> programs, TimeSpan timeout)
    {
        List<(RunningProgram Program, Process Process)> ending = [];
        List<RunningProgram> failed = [];
        foreach (var program in programs)
        {
            Process process;
            try { process = Process.GetProcessById(program.Id); }
            catch (ArgumentException) { continue; }
            // The id may belong to another program by now.
            if (!IsStill(program))
            {
                process.Dispose();
                continue;
            }
            try
            {
                // With what it started: ending "npm run dev" also ends the vite it runs, as closing its terminal would.
                process.Kill(entireProcessTree: true);
                ending.Add((program, process));
            }
            // Gone already.
            catch (InvalidOperationException) { process.Dispose(); }
            // It is ending, but something it started could not be ended.
            catch (AggregateException) { ending.Add((program, process)); }
            // Not this user's to end (run as administrator).
            catch (Exception e) when (e is Win32Exception or NotSupportedException)
            {
                if (!HasExited(process)) failed.Add(program);
                process.Dispose();
            }
        }
        var deadline = DateTime.UtcNow + timeout;
        foreach (var (program, process) in ending)
        {
            using (process)
            {
                var left = deadline - DateTime.UtcNow;
                if (!process.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero)) failed.Add(program);
            }
        }
        return failed;
    }

    private static bool IsStill(RunningProgram program)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, program.Id);
        return !handle.IsInvalid && string.Equals(ImagePath(handle), program.ImagePath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }
    }

    private static string? ImagePath(SafeProcessHandle handle)
    {
        var buffer = new StringBuilder(32768);
        var size = buffer.Capacity;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
    }

    /// <summary>
    /// The command line Windows keeps for the process (ProcessCommandLineInformation, Windows 8.1 and later): a
    /// UNICODE_STRING whose text follows it in the same buffer.
    /// </summary>
    private static string? CommandLine(SafeProcessHandle handle)
    {
        var size = 2048;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out var needed);
                // STATUS_INFO_LENGTH_MISMATCH, STATUS_BUFFER_OVERFLOW, STATUS_BUFFER_TOO_SMALL.
                if (status is 0xC0000004 or 0x80000005 or 0xC0000023)
                {
                    size = Math.Max(needed, size * 2);
                    continue;
                }
                if (status != 0) return null;
                var bytes = (ushort)Marshal.ReadInt16(buffer);
                var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return bytes == 0 || text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, bytes / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }
}

/// <summary>The TCP ports programs listen on, IPv4 and IPv6 (GetExtendedTcpTable, TCP_TABLE_OWNER_PID_LISTENER).</summary>
internal static class TcpListeners
{
    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort, int family, int tableClass, uint reserved);

    /// <summary>Every listening (port, process id) pair.</summary>
    public static List<(int Port, int Pid)> All()
    {
        List<(int Port, int Pid)> found = [];
        // MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID: row size, then where the local port and the owner are.
        Read(found, family: 2, rowSize: 24, portOff: 8, pidOff: 20);
        Read(found, family: 23, rowSize: 56, portOff: 20, pidOff: 52);
        return found;
    }

    public static Dictionary<int, IReadOnlyList<int>> ByProcess() =>
        All().GroupBy(l => l.Pid).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(l => l.Port).Distinct().Order().ToList());

    private static void Read(List<(int Port, int Pid)> found, int family, int rowSize, int portOff, int pidOff)
    {
        var size = 0;
        if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0) != 122 || size <= 0) return;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var r = GetExtendedTcpTable(buf, ref size, false, family, 3, 0);
                if (r == 122) continue;
                if (r != 0) return;
                var count = Marshal.ReadInt32(buf);
                for (var i = 0; i < count; i++)
                {
                    var row = buf + 4 + i * rowSize;
                    var raw = (uint)Marshal.ReadInt32(row + portOff);
                    found.Add(((int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)), Marshal.ReadInt32(row + pidOff)));
                }
                return;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}
