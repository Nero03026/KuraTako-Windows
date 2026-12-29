using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using KuraTako.Core.Runtimes;

namespace KuraTako.NodeShim;

/// <summary>Runs the Node.js version the current project asks for, and otherwise behaves as if it were that program.</summary>
internal static unsafe partial class Program
{
    private static int Main()
    {
        try
        {
            var self = Environment.ProcessPath!;
            var shims = Path.GetDirectoryName(self)!;
            var launch = NodeShims.Resolve(Path.GetDirectoryName(shims)!, Path.GetFileNameWithoutExtension(self), Environment.CurrentDirectory);
            // What the program starts in turn (npm scripts, npm.cmd) uses the same version, without going through a shim again.
            if (launch.PathEntries.Count > 0) Environment.SetEnvironmentVariable("PATH", NodeShims.PathWith(launch.PathEntries, Environment.GetEnvironmentVariable("PATH"), shims));
            return Run(launch);
        }
        catch (Exception e) when (e is NodeShimException or IOException or UnauthorizedAccessException) { return Fail(e.Message); }
    }

    private static int Run(NodeLaunch launch)
    {
        // The arguments are passed on exactly as received: taking them apart and quoting them again could change them.
        var commandLine = $"\"{launch.Executable}\"" + (launch.Script is { } s ? $" \"{s}\"" : string.Empty) + ArgumentTail(new string(GetCommandLineW()));

        // Ctrl+C reaches the program too, which decides what to do with it; the shim only waits. Not SetConsoleCtrlHandler(null, true): the program would inherit that.
        SetConsoleCtrlHandler(&OnConsoleEvent, 1);

        // The same startup information as the shim got, including the C runtime's extra handles (lpReserved2) that Node.js uses for its IPC channel.
        STARTUPINFOW startup; GetStartupInfoW(&startup); startup.lpReserved = null;
        // Without a console (a detached background process) the program would get a new, visible one.
        var flags = CREATE_SUSPENDED | (GetConsoleCP() == 0 ? DETACHED_PROCESS : 0);
        PROCESS_INFORMATION process;
        fixed (char* app = launch.Executable) fixed (char* cmd = (commandLine + '\0').ToCharArray())
            if (CreateProcessW(app, cmd, null, null, 1, flags, null, null, &startup, &process) == 0) return Fail($"無法執行 {launch.Executable}（錯誤 {Marshal.GetLastPInvokeError()}）。");

        // Ending the shim ends the program, as if they were one. What the program starts stays out of the job, so detached programs live on.
        _job = CreateJobObjectW(null, null);
        if (_job != 0 && LimitJob(KILL_ON_JOB_CLOSE | SILENT_BREAKAWAY_OK)) AssignProcessToJobObject(_job, process.hProcess);
        ResumeThread(process.hThread);
        CloseInheritedHandles(&startup);

        WaitForSingleObject(process.hProcess, 0xFFFFFFFF);
        uint code; return GetExitCodeProcess(process.hProcess, &code) != 0 ? unchecked((int)code) : 1;
    }

    private static bool LimitJob(uint flags)
    {
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = default; limits.LimitFlags = flags;
        return SetInformationJobObject(_job, 9, &limits, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)) != 0;
    }

    /// <summary>The program has its own copies. Kept open here, the other end would not notice when the program closes its output or IPC channel.</summary>
    private static void CloseInheritedHandles(STARTUPINFOW* startup)
    {
        HashSet<nint> handles = [GetStdHandle(-10), GetStdHandle(-11), GetStdHandle(-12)];
        // The C runtime's layout: a count, one flag byte for each file descriptor, then the handles.
        var data = startup->lpReserved2; int size = startup->cbReserved2;
        if (data != null && size >= sizeof(int) && Unsafe.ReadUnaligned<int>(data) is var count and > 0 && count <= (size - sizeof(int)) / (1 + sizeof(nint)))
            for (var i = 0; i < count; i++) if ((data[sizeof(int) + i] & FOPEN) != 0) handles.Add(Unsafe.ReadUnaligned<nint>(data + sizeof(int) + count + i * sizeof(nint)));
        foreach (var handle in handles) if (handle is not (0 or -1 or -2)) CloseHandle(handle);
    }

    /// <summary>Everything after the program name, which follows its own rule: up to the closing quote, or to the first blank.</summary>
    private static string ArgumentTail(string commandLine)
    {
        var quoted = false; var i = 0;
        for (; i < commandLine.Length; i++) { var c = commandLine[i]; if (c == '"') quoted = !quoted; else if (!quoted && c is ' ' or '\t') break; }
        return commandLine[i..];
    }

    private static int Fail(string message)
    {
        var text = $"KuraTako：{message}\n"; var error = GetStdHandle(-12); uint done;
        // Straight to the console as Unicode, whatever its code page is; UTF-8 when redirected.
        if (GetConsoleMode(error, &done) != 0) fixed (char* p = text) WriteConsoleW(error, p, (uint)text.Length, &done, null);
        else { using var stream = Console.OpenStandardError(); stream.Write(Encoding.UTF8.GetBytes(text)); }
        return 1;
    }

    [UnmanagedCallersOnly]
    private static int OnConsoleEvent(uint type)
    {
        if (type <= 1) return 1; // Ctrl+C and Ctrl+Break
        // The window closes, or the user signs out: the shim ends now, but the program gets the event too and may take its time to clean up.
        if (_job != 0) LimitJob(SILENT_BREAKAWAY_OK);
        return 0;
    }

    private static nint _job;
    private const byte FOPEN = 0x1;
    private const uint CREATE_SUSPENDED = 0x4, DETACHED_PROCESS = 0x8, SILENT_BREAKAWAY_OK = 0x1000, KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOW { public uint cb; public char* lpReserved, lpDesktop, lpTitle; public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public ushort wShowWindow, cbReserved2; public byte* lpReserved2; public nint hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public nint hProcess, hThread; public uint dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public nuint MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit; public nuint Affinity; public uint PriorityClass, SchedulingClass; public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }

    [LibraryImport("kernel32.dll")] private static partial char* GetCommandLineW();
    [LibraryImport("kernel32.dll")] private static partial void GetStartupInfoW(STARTUPINFOW* info);
    [LibraryImport("kernel32.dll")] private static partial int SetConsoleCtrlHandler(delegate* unmanaged<uint, int> handler, int add);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial int CreateProcessW(char* app, char* cmd, void* pa, void* ta, int inherit, uint flags, void* env, char* cwd, STARTUPINFOW* si, PROCESS_INFORMATION* pi);
    [LibraryImport("kernel32.dll")] private static partial nint CreateJobObjectW(void* attributes, char* name);
    [LibraryImport("kernel32.dll")] private static partial int SetInformationJobObject(nint job, int kind, void* info, uint size);
    [LibraryImport("kernel32.dll")] private static partial int AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32.dll")] private static partial uint ResumeThread(nint thread);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint handle, uint ms);
    [LibraryImport("kernel32.dll")] private static partial int GetExitCodeProcess(nint process, uint* code);
    [LibraryImport("kernel32.dll")] private static partial nint GetStdHandle(int id);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] private static partial uint GetConsoleCP();
    [LibraryImport("kernel32.dll")] private static partial int GetConsoleMode(nint handle, uint* mode);
    [LibraryImport("kernel32.dll")] private static partial int WriteConsoleW(nint handle, char* text, uint length, uint* written, void* reserved);
}
