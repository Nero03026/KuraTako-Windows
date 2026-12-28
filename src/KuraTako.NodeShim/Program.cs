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
            var nodeDirectory = Path.GetDirectoryName(Path.GetDirectoryName(self))!;
            var launch = NodeShims.Resolve(nodeDirectory, Path.GetFileNameWithoutExtension(self), Environment.CurrentDirectory);
            // What the program starts in turn (npm scripts, npm.cmd) uses the same version, without going through a shim again.
            if (launch.PathEntries.Count > 0) Environment.SetEnvironmentVariable("PATH", string.Join(';', [.. launch.PathEntries, Environment.GetEnvironmentVariable("PATH")]));
            return Run(launch);
        }
        catch (Exception e) when (e is NodeShimException or IOException or UnauthorizedAccessException) { return Fail(e.Message); }
    }

    private static int Run(NodeLaunch launch)
    {
        // The arguments are passed on exactly as received: taking them apart and quoting them again could change them.
        var commandLine = $"\"{launch.Executable}\"" + (launch.Script is { } s ? $" \"{s}\"" : string.Empty) + ArgumentTail(new string(GetCommandLineW()));

        // Ctrl+C reaches the program too, which decides what to do with it; the shim only waits. Not SetConsoleCtrlHandler(null, true): the program would inherit that.
        SetConsoleCtrlHandler(&IgnoreInterrupt, 1);

        // The same startup information as the shim got, including the C runtime's extra handles (lpReserved2) that Node.js uses for its IPC channel.
        STARTUPINFOW startup; GetStartupInfoW(&startup); startup.lpReserved = null;
        PROCESS_INFORMATION process;
        fixed (char* app = launch.Executable) fixed (char* cmd = (commandLine + '\0').ToCharArray())
            if (CreateProcessW(app, cmd, null, null, 1, CREATE_SUSPENDED, null, null, &startup, &process) == 0) return Fail($"無法執行 {launch.Executable}（錯誤 {Marshal.GetLastPInvokeError()}）。");

        // Ending the shim ends the program, as if they were one. What the program starts stays out of the job, so detached programs live on.
        var job = CreateJobObjectW(null, null);
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = default; limits.LimitFlags = KILL_ON_JOB_CLOSE | SILENT_BREAKAWAY_OK;
        if (job != 0 && SetInformationJobObject(job, 9, &limits, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)) != 0) AssignProcessToJobObject(job, process.hProcess);
        ResumeThread(process.hThread);

        WaitForSingleObject(process.hProcess, 0xFFFFFFFF);
        uint code; return GetExitCodeProcess(process.hProcess, &code) != 0 ? unchecked((int)code) : 1;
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
    private static int IgnoreInterrupt(uint type) => type <= 1 ? 1 : 0; // Ctrl+C and Ctrl+Break

    private const uint CREATE_SUSPENDED = 0x4, SILENT_BREAKAWAY_OK = 0x1000, KILL_ON_JOB_CLOSE = 0x2000;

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
    [LibraryImport("kernel32.dll")] private static partial int GetConsoleMode(nint handle, uint* mode);
    [LibraryImport("kernel32.dll")] private static partial int WriteConsoleW(nint handle, char* text, uint length, uint* written, void* reserved);
}
