using System.Collections.ObjectModel;
using KuraTako.Core.Binaries;

namespace KuraTako.App.ViewModels;

public enum ScoopJobState
{
    Running,
    Succeeded,
    Failed,
    Canceled,
}

/// <summary>A Scoop run started from the UI (installing Scoop or a package), with its live output. UI thread only.</summary>
public sealed class ScoopJob(string subject) : ObservableObject
{
    private const int MaxLines = 2000;
    private readonly CancellationTokenSource _cancellation = new();
    private ScoopJobState _state = ScoopJobState.Running;
    private string _status = "準備中…";

    /// <summary>What is being installed, e.g. 「MariaDB 最新穩定版」 or 「Scoop」.</summary>
    public string Subject { get; } = subject;

    /// <summary>The headline, which states the outcome once there is one.</summary>
    public string Title => _state switch
    {
        ScoopJobState.Running => $"正在安裝 {Subject}",
        ScoopJobState.Succeeded => $"已安裝 {Subject}",
        ScoopJobState.Failed => $"無法安裝 {Subject}",
        _ => $"已取消安裝 {Subject}",
    };

    public ObservableCollection<string> Output { get; } = [];

    /// <summary>The latest progress line while running; the outcome once finished.</summary>
    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public ScoopJobState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(Title));
        }
    }

    public bool IsRunning => _state == ScoopJobState.Running;

    /// <summary>The user closed its card; it stays the latest job until another one starts.</summary>
    public bool IsDismissed { get; private set; }

    public void Dismiss() => IsDismissed = !IsRunning;

    public CancellationToken CancellationToken => _cancellation.Token;

    public void Cancel()
    {
        if (IsRunning) _cancellation.Cancel();
    }

    public void Append(string line)
    {
        if (Output.Count >= MaxLines) Output.RemoveAt(0);
        Output.Add(line);
        if (IsRunning) Status = line.StartsWith(ScoopCli.StepPrefix, StringComparison.Ordinal) ? line[ScoopCli.StepPrefix.Length..] : line;
    }

    public void Finish(ScoopJobState state, string status)
    {
        Status = status;
        State = state;
    }
}
