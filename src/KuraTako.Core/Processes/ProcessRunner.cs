using System.Diagnostics;
using System.Text;

namespace KuraTako.Core.Processes;

/// <summary>
/// One-shot subprocess execution (initdb, pg_ctl, mysqladmin, <c>--version</c> probes).
/// Output streams are read asynchronously, so a chatty child can never deadlock on a full pipe,
/// and decoded per line with <see cref="ConsoleText"/>.
/// </summary>
public static class ProcessRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs the command and returns its exit code with stdout and stderr interleaved by line.
    /// On timeout or cancellation the whole process tree is killed; timeout is reported via
    /// <see cref="ProcessResult.TimedOut"/>, cancellation by throwing. <paramref name="onLine"/>, if given, also
    /// receives each line as it arrives (on a pool thread), for live progress.
    /// </summary>
    /// <exception cref="System.ComponentModel.Win32Exception">The executable could not be started.</exception>
    public static async Task<ProcessResult> RunAsync(CommandSpec spec, TimeSpan? timeout = null, CancellationToken cancellationToken = default,
        Action<string>? onLine = null)
    {
        using var process = new Process { StartInfo = CreateStartInfo(spec) };
        var output = new StringBuilder();
        var gate = new object();
        void OnLine(string line)
        {
            lock (gate)
            {
                output.AppendLine(line);
                onLine?.Invoke(line); // inside the lock: stdout and stderr pumps call in, and order must match the output
            }
        }

        process.Start();
        var pumps = Task.WhenAll(
            ConsoleText.PumpLinesAsync(process.StandardOutput.BaseStream, OnLine),
            ConsoleText.PumpLinesAsync(process.StandardError.BaseStream, OnLine));

        using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            cancellationToken.ThrowIfCancellationRequested();
            timedOut = true;
        }
        // Bounded: a grandchild that inherited the pipes could keep them open indefinitely.
        await DrainAsync(pumps).ConfigureAwait(false);

        string text;
        lock (gate) text = output.ToString();
        return new ProcessResult(timedOut ? -1 : process.ExitCode, text, timedOut);
    }

    public static ProcessStartInfo CreateStartInfo(CommandSpec spec)
    {
        var psi = new ProcessStartInfo(spec.ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            WorkingDirectory = spec.WorkingDirectory ?? Path.GetDirectoryName(spec.ExecutablePath) ?? string.Empty,
        };
        foreach (var arg in spec.Arguments) psi.ArgumentList.Add(arg);

        // Engines load DLLs and helper executables from their own bin directory.
        var exeDir = Path.GetDirectoryName(spec.ExecutablePath);
        if (!string.IsNullOrEmpty(exeDir))
        {
            var current = psi.Environment.TryGetValue("PATH", out var p) ? p : null;
            psi.Environment["PATH"] = string.IsNullOrEmpty(current) ? exeDir : exeDir + Path.PathSeparator + current;
        }
        foreach (var (key, value) in spec.Environment) psi.Environment[key] = value;
        return psi;
    }

    /// <summary>Waits up to <paramref name="maxWait"/> (default 2 s) for output pumps to reach EOF.</summary>
    public static Task DrainAsync(Task pumps, TimeSpan? maxWait = null) =>
        Task.WhenAny(pumps, Task.Delay(maxWait ?? TimeSpan.FromSeconds(2)));

    public static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { } // already exited
        catch (System.ComponentModel.Win32Exception) { } // access denied or exiting
    }

    /// <summary>
    /// The line that explains a failure: the first one carrying an error marker (PostgreSQL <c>FATAL:</c>,
    /// MySQL <c>[ERROR]</c>, <c>initdb: error:</c> …), cut to start at the marker so log prefixes such as
    /// timestamps don't hide it, plus a following <c>HINT:</c> / <c>DETAIL:</c> line. Otherwise the last lines.
    /// </summary>
    public static string SummarizeErrorOutput(string output)
    {
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < lines.Length; i++)
        {
            var at = ErrorMarkers.Select(m => lines[i].IndexOf(m, StringComparison.OrdinalIgnoreCase)).Where(p => p >= 0).DefaultIfEmpty(-1).Min();
            if (at < 0) continue;
            var summary = lines[i][at..];
            if (i + 1 < lines.Length && FollowUpMarkers.FirstOrDefault(m => lines[i + 1].Contains(m, StringComparison.Ordinal)) is { } follow)
                summary += " " + lines[i + 1][lines[i + 1].IndexOf(follow, StringComparison.Ordinal)..];
            return summary;
        }
        return string.Join(" | ", lines.TakeLast(3));
    }

    private static readonly string[] ErrorMarkers = ["FATAL:", "PANIC:", "ERROR:", "[ERROR]", "error:"];
    private static readonly string[] FollowUpMarkers = ["HINT:", "DETAIL:"];
}

public static class AnsiText
{
    /// <summary>Removes ANSI CSI escape sequences (colors, cursor movement).</summary>
    public static string Strip(string text)
    {
        if (!text.Contains('\u001b')) return text;
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '[')
            {
                i += 2;
                while (i < text.Length && !char.IsAsciiLetter(text[i])) i++;
                continue;
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }
}
