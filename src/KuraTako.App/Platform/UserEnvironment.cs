using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using KuraTako.Core.Runtimes;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace KuraTako.App.Platform;

/// <summary>
/// The user's variables in <c>HKCU\Environment</c>, written through the registry API: <c>Environment.SetEnvironmentVariable(…,
/// EnvironmentVariableTarget.User)</c> stores every value as REG_SZ, so a PATH holding <c>%USERPROFILE%</c> would stop
/// expanding. The machine's variables are only read.
/// </summary>
/// <param name="userKey">The key under HKCU. Development can point it elsewhere (<c>KURATAKO_ENVIRONMENT_KEY</c>) so trying
/// the app leaves the real PATH alone; nothing is broadcast then.</param>
public sealed class RegistryUserEnvironment(string userKey = RegistryUserEnvironment.UserKey) : IUserEnvironment
{
    public const string UserKey = "Environment";
    private const string MachineKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public string? GetUser(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(userKey);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void SetUser(string name, string? value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(userKey, writable: true);
        if (value is null) { key.DeleteValue(name, throwOnMissingValue: false); return; }
        var exists = key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
        var kind = exists ? key.GetValueKind(name) : RegistryValueKind.Unknown;
        // Keep an expandable value expandable; make one expandable when it starts referring to other variables.
        if (kind != RegistryValueKind.ExpandString)
            kind = value.Contains('%') || (!exists && name.Equals(RuntimeDefaults.PathVariable, StringComparison.OrdinalIgnoreCase))
                ? RegistryValueKind.ExpandString : RegistryValueKind.String;
        key.SetValue(name, value, kind);
    }

    public string? GetMachine(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(MachineKey);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public string Expand(string value) => Environment.ExpandEnvironmentVariables(value);

    public void Broadcast()
    {
        if (userKey != UserKey) return;
        // What the System Properties dialog sends: Explorer rereads the variables, so the terminals it starts get them.
        SendMessageTimeoutW(HwndBroadcast, WmSettingChange, IntPtr.Zero, "Environment", SmtoAbortIfHung, 5000, out _);
    }

    private static readonly IntPtr HwndBroadcast = new(0xFFFF);
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}

/// <summary>Directory junctions (mount points), which any user can create: no administrator rights, no developer mode.</summary>
public sealed class WindowsJunctions : IJunctions
{
    public void Create(string link, string target)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"找不到資料夾「{full}」。");
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException($"「{full}」是網路位置，Windows 的 junction 只能指向本機的資料夾。");
        Directory.CreateDirectory(link);
        try
        {
            using var handle = CreateFileW(link, GenericWrite, 0, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception();
            var substitute = Encoding.Unicode.GetBytes(@"\??\" + full);
            var print = Encoding.Unicode.GetBytes(full);
            // REPARSE_DATA_BUFFER for a mount point: tag, data length, reserved, then four offsets/lengths and both names, each null-terminated.
            var names = substitute.Length + 2 + print.Length + 2;
            var buffer = new byte[16 + names];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, IoReparseTagMountPoint);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), (ushort)(8 + names));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)substitute.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), (ushort)(substitute.Length + 2));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), (ushort)print.Length);
            substitute.CopyTo(buffer, 16);
            print.CopyTo(buffer, 16 + substitute.Length + 2);
            if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new Win32Exception();
        }
        catch
        {
            try { Directory.Delete(link); } catch (IOException) { }
            throw;
        }
    }

    public string? Target(string link)
    {
        try
        {
            var info = new DirectoryInfo(link);
            if (!info.Exists || !info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not { } target) return null;
            if (target.StartsWith(@"\??\", StringComparison.Ordinal)) target = target[4..];
            return Path.GetFullPath(target, Path.GetDirectoryName(info.FullName)!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Delete(string link)
    {
        var info = new DirectoryInfo(link);
        if (!info.Exists) return;
        // Only ever the link (or an empty folder left by a failed attempt), never a real folder's contents.
        if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.EnumerateFileSystemInfos().Any())
            throw new IOException($"「{link}」不是 KuraTako 建立的連結，KuraTako 不會刪除它。請自行移走這個資料夾後再試一次。");
        info.Delete();
    }

    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint IoReparseTagMountPoint = 0xA0000003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
