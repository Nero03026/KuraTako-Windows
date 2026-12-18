namespace KuraTako.Core.Processes;

/// <summary>
/// A process to launch. Arguments are passed one by one through <c>ProcessStartInfo.ArgumentList</c>,
/// so no value in them is ever re-parsed as part of a command line.
/// </summary>
public sealed record CommandSpec(string ExecutablePath, IReadOnlyList<string> Arguments)
{
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public string? WorkingDirectory { get; init; }

    /// <summary>For logs only: a readable rendering, not something to execute.</summary>
    public string DisplayText => string.Join(' ', new[] { ExecutablePath }.Concat(Arguments).Select(QuoteForDisplay));

    private static string QuoteForDisplay(string value) =>
        value.Length == 0 || value.Any(c => char.IsWhiteSpace(c) || c == '"') ? $"\"{value.Replace("\"", "\\\"")}\"" : value;
}

public sealed record ProcessResult(int ExitCode, string Output, bool TimedOut = false)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}
