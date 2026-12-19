using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Processes;

/// <summary>
/// A program running on this computer, as Task Manager lists it. <see cref="ImagePath"/> is where its executable
/// really is: Windows reports a program started through a link (KuraTako's default versions are junctions) by the
/// link's path, and that path no longer says which version, or which Scoop, the program holds open.
/// </summary>
public sealed record RunningProgram(int Id, string ImagePath, string? CommandLine, IReadOnlyList<int> Ports)
{
    public string Name => RunningPrograms.FileName(ImagePath);

    /// <summary>The command line without the program itself, such as <c>artisan serve</c>; null when it can't be read.</summary>
    public string? Arguments => RunningPrograms.ArgumentsOf(CommandLine);

    /// <summary>For lists: <c>node.exe（PID 4242）Port 3000、24678</c>.</summary>
    public string Describe() => $"{Name}（PID {Id}）" + (Ports.Count > 0 ? $"Port {string.Join("、", Ports)}" : string.Empty);

    /// <summary>
    /// What the user ran, about as they would have typed it: <c>php artisan serve</c>, <c>node npm-cli.js run dev</c>.
    /// Full paths among the arguments show only their file name; <see cref="CommandLine"/> has them whole.
    /// </summary>
    public string Title => Arguments is { Length: > 0 } args ? $"{Path.GetFileNameWithoutExtension(Name)} {RunningPrograms.ShortArguments(args)}" : Name;
}

/// <summary>Lists and ends running programs. Win32 in the App; Core decides which ones matter.</summary>
public interface IRunningPrograms
{
    /// <summary>
    /// The running programs whose real executable path <paramref name="include"/> accepts, with their command lines
    /// and the TCP ports they listen on. Programs this user may not inspect (other users', protected ones) are left out.
    /// </summary>
    IReadOnlyList<RunningProgram> List(Func<string, bool> include);

    /// <summary><paramref name="directory"/> with every link on the way resolved; as given when it doesn't exist.</summary>
    string RealPath(string directory);

    /// <summary>Ends the programs at once, as Task Manager's "End task" does, and waits up to <paramref name="timeout"/>
    /// for them to go. Returns the ones still running: those this user may not end (run as administrator).</summary>
    IReadOnlyList<RunningProgram> End(IReadOnlyList<RunningProgram> programs, TimeSpan timeout);
}

public static class RunningPrograms
{
    /// <summary>The PHP or Node.js a program is, by its executable's name (php.exe, node.exe), wherever it lives.</summary>
    public static RuntimeType? RuntimeOf(string imagePath)
    {
        var name = FileName(imagePath);
        foreach (var runtime in Enum.GetValues<RuntimeType>())
            if (string.Equals(name, runtime.Metadata().Executable, StringComparison.OrdinalIgnoreCase)) return runtime;
        return null;
    }

    /// <summary>
    /// Accepts an executable inside any of <paramref name="directories"/>: what blocks deleting them, as Windows
    /// doesn't delete a running program or a DLL it loaded. Give each folder as given and as <see
    /// cref="IRunningPrograms.RealPath"/> returns it, since the executable's path is the real one.
    /// </summary>
    public static Func<string, bool> Inside(IEnumerable<string> directories)
    {
        var list = directories.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return path => list.Any(d => PathSafety.IsWithin(path, d));
    }

    /// <summary>
    /// The arguments of a Windows command line: everything after the program, which is quoted or ends at the first
    /// space, as CommandLineToArgvW reads the first argument. Null when <paramref name="commandLine"/> is null.
    /// </summary>
    public static string? ArgumentsOf(string? commandLine)
    {
        if (commandLine is null) return null;
        var line = commandLine.TrimStart();
        int end;
        if (line.StartsWith('"'))
        {
            var close = line.IndexOf('"', 1);
            end = close < 0 ? line.Length : close + 1;
        }
        else
        {
            end = line.IndexOfAny([' ', '\t']);
            if (end < 0) end = line.Length;
        }
        return line[end..].Trim();
    }

    /// <summary>The last part of a Windows path, on any OS (tests run on macOS too).</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>
    /// <paramref name="arguments"/> with each full Windows path (<c>C:\…\vite.js</c>, quoted or not) cut to its file
    /// name, for a short title; the rest as written.
    /// </summary>
    public static string ShortArguments(string arguments)
    {
        List<string> tokens = [];
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in arguments)
        {
            if (c == '"') quoted = !quoted;
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) tokens.Add(current.ToString());
                current.Clear();
            }
            else current.Append(c);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return string.Join(' ', tokens.Select(t =>
        {
            var bare = t.Trim('"');
            var full = (bare.Length > 3 && char.IsAsciiLetter(bare[0]) && bare[1] == ':' && bare[2] is '\\' or '/') || bare.StartsWith(@"\\", StringComparison.Ordinal);
            if (!full) return t;
            var name = FileName(bare.TrimEnd('\\', '/'));
            return name.Contains(' ') ? $"\"{name}\"" : name;
        }));
    }

    /// <summary>Whether the two lists hold the same programs with the same ports, for refreshing a list only when it changed.</summary>
    public static bool SameAs(IReadOnlyList<RunningProgram> a, IReadOnlyList<RunningProgram> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Id == p.Second.Id && p.First.Ports.SequenceEqual(p.Second.Ports) &&
                                                p.First.CommandLine == p.Second.CommandLine);
}
