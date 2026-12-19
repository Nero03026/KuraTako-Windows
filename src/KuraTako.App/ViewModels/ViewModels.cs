using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KuraTako.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T slot, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(slot, value)) return false;
        slot = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>ObservableCollection that replaces all items with a single Reset notification instead of N+1 change events.</summary>
public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new(nameof(Count)));
        OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>Unique reference-identity wrapper for ListView log rows (prevents WinUI UI Automation freeze on duplicate strings).</summary>
public sealed class LogLine(string text)
{
    public string Text { get; } = text;
    public override string ToString() => Text;
}

public static class AppBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = [];

    public static SolidColorBrush FromHex(string hex)
    {
        if (Cache.TryGetValue(hex, out var brush)) return brush;
        var v = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Cache[hex] = new SolidColorBrush(Color.FromArgb(0xFF, (byte)(v >> 16), (byte)(v >> 8), (byte)v));
    }

    public static SolidColorBrush Accent(DatabaseEngineType engine) => FromHex(engine.Metadata().AccentColorHex);
    public static SolidColorBrush Accent(RuntimeType runtime) => FromHex(runtime.Metadata().AccentColorHex);
    public static SolidColorBrush Status(InstanceStatus status) => FromHex(status switch
    {
        InstanceStatus.Running => "#34C759",
        InstanceStatus.Starting or InstanceStatus.Stopping => "#FF9F0A",
        InstanceStatus.Error => "#FF3B30",
        _ => "#8E8E93",
    });
}

public enum InstallJobState { Running, Succeeded, Failed, Canceled }

/// <summary>
/// Installing or removing a version in the background: with Scoop, or a download from the official site
/// (<see cref="KuraTako.Core.Runtimes.RuntimeInstaller"/>). The Version Center shows it; one runs at a time.
/// </summary>
/// <param name="verb">安裝, 移除 or 下載.</param>
public sealed class InstallJob(string subject, string verb) : ObservableObject
{
    private const int MaxLines = 2000;
    private readonly CancellationTokenSource _cts = new();

    public string Subject { get; } = subject;
    public string Verb { get; } = verb;
    public ObservableCollection<LogLine> Output { get; } = [];
    public bool IsRunning => State == InstallJobState.Running;
    public bool IsDismissed { get; private set; }
    public CancellationToken CancellationToken => _cts.Token;

    public string Title => State switch
    {
        InstallJobState.Running => $"正在{Verb} {Subject}",
        InstallJobState.Succeeded => $"已{Verb} {Subject}",
        InstallJobState.Failed => $"無法{Verb} {Subject}",
        _ => $"已取消{Verb} {Subject}",
    };

    public string Status { get; private set => Set(ref field, value); } = "準備中…";

    /// <summary>When it started; the job card shows how long it has run, since extracting and the antivirus scan that
    /// follows can take minutes without visible progress.</summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    /// <summary>How long it ran, once it ended.</summary>
    public TimeSpan? Duration { get; private set; }

    public TimeSpan Elapsed => Duration ?? DateTimeOffset.Now - StartedAt;

    /// <summary>How far along it is, 0 to 100, when that is known (a download); null shows the bar without a value.</summary>
    public double? Percent { get; private set => Set(ref field, value); }

    public InstallJobState State
    {
        get;
        private set { if (Set(ref field, value)) { OnPropertyChanged(nameof(IsRunning)); OnPropertyChanged(nameof(Title)); } }
    } = InstallJobState.Running;

    public void Dismiss() => IsDismissed = !IsRunning;
    public void Cancel() { if (IsRunning) _cts.Cancel(); }

    public void Append(string line)
    {
        if (Output.Count >= MaxLines) Output.RemoveAt(0);
        Output.Add(new LogLine(line));
        if (IsRunning) Status = line.StartsWith(ScoopCli.StepPrefix, StringComparison.Ordinal) ? line[ScoopCli.StepPrefix.Length..] : line;
    }

    /// <summary>The current step, without adding a log line (a download's progress).</summary>
    public void Report(string status, double? percent) { if (!IsRunning) return; Status = status; Percent = percent; }

    public void Finish(InstallJobState state, string status) { Duration = DateTimeOffset.Now - StartedAt; Status = status; State = state; }
}

public sealed class InstanceViewModel : ObservableObject
{
    public InstanceViewModel(DatabaseInstance instance, IEnumerable<string> initialLogs)
    {
        Instance = instance;
        foreach (var line in initialLogs) Logs.Add(new LogLine(line));
    }

    public DatabaseInstance Instance
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            foreach (var p in (ReadOnlySpan<string>)[nameof(Name), nameof(Subtitle), nameof(Details), nameof(ConnectionUrl), nameof(CliCommand), nameof(AutoStart), nameof(LockCustomConfig)])
                OnPropertyChanged(p);
        }
    } = null!;

    public Guid Id => Instance.Id;
    public DatabaseEngineType Engine => Instance.Engine;
    public string Name => Instance.Name;
    public string EngineName => Instance.Engine.DisplayName();
    public string Subtitle => $"{EngineName} {Instance.Version} · :{Instance.Port}";
    public string Details => $"{EngineName} {Instance.Version} · {Instance.BinarySource.BadgeTitle()} · Port {Instance.Port}";
    public SolidColorBrush AccentBrush => AppBrushes.Accent(Instance.Engine);
    public bool AutoStart => Instance.Options.AutoStart;
    public bool LockCustomConfig => Instance.Options.LockCustomConfig;
    public string ConnectionUrl => EngineDriver.For(Instance.Engine).ConnectionUrl(Instance);
    public string? CliCommand => EngineDriver.For(Instance.Engine).CliCommand(Instance);
    public bool HasCli => CliCommand is not null;

    public void RefreshCli() { OnPropertyChanged(nameof(CliCommand)); OnPropertyChanged(nameof(HasCli)); }

    public InstanceStatus Status
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            foreach (var p in (ReadOnlySpan<string>)[nameof(StatusLabel), nameof(StatusBrush), nameof(IsActive), nameof(IsBusy), nameof(CanStart), nameof(CanStop), nameof(StartVisibility), nameof(StopVisibility), nameof(BusyVisibility)])
                OnPropertyChanged(p);
        }
    } = InstanceStatus.Stopped;

    public string StatusLabel => Status.Label();
    public SolidColorBrush StatusBrush => AppBrushes.Status(Status);
    public bool IsActive => Status.IsActive();
    public bool IsBusy => Status is InstanceStatus.Starting or InstanceStatus.Stopping;
    public bool CanStart => Status is InstanceStatus.Stopped or InstanceStatus.Error;
    public bool CanStop => Status == InstanceStatus.Running;
    public Visibility StartVisibility => CanStart ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StopVisibility => CanStart ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    public int? Pid { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(PidText)); } }
    public string PidText => Pid?.ToString(CultureInfo.InvariantCulture) ?? "—";

    public long MemoryBytes { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(MemoryText)); } }
    public string MemoryText => MemoryBytes > 0 ? Format.Bytes(MemoryBytes) : "—";

    public DateTimeOffset? StartedAt { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(UptimeText)); } }
    public string UptimeText => StartedAt is { } t ? Format.Duration(DateTimeOffset.Now - t) : "—";
    public void Tick() => OnPropertyChanged(nameof(UptimeText));

    public string? LastError { get; set { if (Set(ref field, value)) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(ErrorVisibility)); } } }
    public bool HasError => !string.IsNullOrEmpty(LastError);
    public Visibility ErrorVisibility => HasError ? Visibility.Visible : Visibility.Collapsed;

    public string? ConnectionTestText { get; set => Set(ref field, value); }
    public bool IsTestingConnection { get; set => Set(ref field, value); }
    public ObservableCollection<LogLine> Logs { get; } = [];

    public void AppendLogs(IEnumerable<string> lines)
    {
        foreach (var line in lines) Logs.Add(new LogLine(line));
        while (Logs.Count > InstanceProcessManager.MaxBufferedLines) Logs.RemoveAt(0);
    }

    public void MarkStopped() { Status = InstanceStatus.Stopped; Pid = null; MemoryBytes = 0; StartedAt = null; ConnectionTestText = null; }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    public static string Duration(TimeSpan span) =>
        span <= TimeSpan.Zero ? "0 分 0 秒" :
        span.TotalDays >= 1 ? $"{(int)span.TotalDays} 天 {span.Hours} 小時" :
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} 小時 {span.Minutes} 分" : $"{span.Minutes} 分 {span.Seconds} 秒";
}
