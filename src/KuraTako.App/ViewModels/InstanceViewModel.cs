using System.Collections.ObjectModel;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace KuraTako.App.ViewModels;

/// <summary>One instance plus its runtime state, for binding. UI thread only.</summary>
public sealed class InstanceViewModel : ObservableObject
{
    private DatabaseInstance _instance;
    private InstanceStatus _status = InstanceStatus.Stopped;
    private int? _pid;
    private long _memoryBytes;
    private string? _lastError;
    private string? _connectionTestText;
    private bool _connectionTestSucceeded;
    private bool _isTestingConnection;
    private DateTimeOffset? _startedAt;

    public InstanceViewModel(DatabaseInstance instance, IEnumerable<string> initialLogs)
    {
        _instance = instance;
        foreach (var line in initialLogs) Logs.Add(new LogLine(line));
    }

    public DatabaseInstance Instance
    {
        get => _instance;
        set
        {
            if (!Set(ref _instance, value)) return;
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(ConnectionUrl));
            OnPropertyChanged(nameof(CliCommand));
            OnPropertyChanged(nameof(AutoStart));
            OnPropertyChanged(nameof(LockCustomConfig));
        }
    }

    public Guid Id => _instance.Id;
    public DatabaseEngineType Engine => _instance.Engine;
    public string Name => _instance.Name;
    public string EngineName => _instance.Engine.DisplayName();
    public string Subtitle => $"{EngineName} {_instance.Version} · :{_instance.Port}";
    public string Details => $"{EngineName} {_instance.Version} · {_instance.BinarySource.BadgeTitle()} · Port {_instance.Port}";
    public SolidColorBrush AccentBrush => AppBrushes.Accent(_instance.Engine);
    public bool AutoStart => _instance.Options.AutoStart;
    public bool LockCustomConfig => _instance.Options.LockCustomConfig;

    public string ConnectionUrl => EngineDriver.For(_instance.Engine).ConnectionUrl(_instance);
    public string? CliCommand => EngineDriver.For(_instance.Engine).CliCommand(_instance);
    public bool HasCli => CliCommand is not null;

    /// <summary>The CLI is looked up on disk each time; call after installing one (e.g. mongosh).</summary>
    public void RefreshCli()
    {
        OnPropertyChanged(nameof(CliCommand));
        OnPropertyChanged(nameof(HasCli));
    }

    public InstanceStatus Status
    {
        get => _status;
        set
        {
            if (!Set(ref _status, value)) return;
            OnPropertyChanged(nameof(StatusLabel));
            OnPropertyChanged(nameof(StatusBrush));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(StartVisibility));
            OnPropertyChanged(nameof(StopVisibility));
            OnPropertyChanged(nameof(BusyVisibility));
        }
    }

    public string StatusLabel => _status.Label();
    public SolidColorBrush StatusBrush => AppBrushes.Status(_status);
    public bool IsActive => _status.IsActive();
    public bool IsBusy => _status is InstanceStatus.Starting or InstanceStatus.Stopping;
    public bool CanStart => _status is InstanceStatus.Stopped or InstanceStatus.Error;
    public bool CanStop => _status == InstanceStatus.Running;
    public Visibility StartVisibility => CanStart ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StopVisibility => CanStart ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    public int? Pid
    {
        get => _pid;
        set { if (Set(ref _pid, value)) OnPropertyChanged(nameof(PidText)); }
    }

    public string PidText => _pid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";

    public long MemoryBytes
    {
        get => _memoryBytes;
        set { if (Set(ref _memoryBytes, value)) OnPropertyChanged(nameof(MemoryText)); }
    }

    public string MemoryText => _memoryBytes > 0 ? Format.Bytes(_memoryBytes) : "—";

    public DateTimeOffset? StartedAt
    {
        get => _startedAt;
        set { if (Set(ref _startedAt, value)) OnPropertyChanged(nameof(UptimeText)); }
    }

    public string UptimeText => _startedAt is { } t ? Format.Duration(DateTimeOffset.Now - t) : "—";

    /// <summary>Called by the resource monitor so the uptime text refreshes.</summary>
    public void Tick() => OnPropertyChanged(nameof(UptimeText));

    public string? LastError
    {
        get => _lastError;
        set { if (Set(ref _lastError, value)) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(ErrorVisibility)); } }
    }

    public bool HasError => !string.IsNullOrEmpty(_lastError);
    public Visibility ErrorVisibility => HasError ? Visibility.Visible : Visibility.Collapsed;

    public string? ConnectionTestText
    {
        get => _connectionTestText;
        set => Set(ref _connectionTestText, value);
    }

    public bool ConnectionTestSucceeded
    {
        get => _connectionTestSucceeded;
        set => Set(ref _connectionTestSucceeded, value);
    }

    public bool IsTestingConnection
    {
        get => _isTestingConnection;
        set => Set(ref _isTestingConnection, value);
    }

    public ObservableCollection<LogLine> Logs { get; } = [];

    public void AppendLogs(IEnumerable<string> lines)
    {
        foreach (var line in lines) Logs.Add(new LogLine(line));
        while (Logs.Count > InstanceProcessManager.MaxBufferedLines) Logs.RemoveAt(0);
    }

    public void MarkStopped()
    {
        Status = InstanceStatus.Stopped;
        Pid = null;
        MemoryBytes = 0;
        StartedAt = null;
        ConnectionTestText = null;
    }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    public static string Duration(TimeSpan span) => span.TotalDays >= 1
        ? $"{(int)span.TotalDays} 天 {span.Hours} 小時"
        : span.TotalHours >= 1 ? $"{(int)span.TotalHours} 小時 {span.Minutes} 分" : $"{Math.Max(0, span.Minutes)} 分 {Math.Max(0, span.Seconds)} 秒";
}
