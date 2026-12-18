namespace KuraTako.Core.Models;

/// <summary>
/// Lenient version parser with a strict total order on (major, minor, patch).
/// Takes the first numeric run in the text, so "mysqld  Ver 8.4.3" parses as 8.4.3.
/// <see cref="Raw"/> is kept for display only and never affects equality or ordering.
/// </summary>
public readonly struct SemanticVersion : IEquatable<SemanticVersion>, IComparable<SemanticVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string Raw { get; }

    public SemanticVersion(string raw)
    {
        Raw = raw ?? string.Empty;
        var parts = ExtractNumericComponents(Raw);
        Major = parts.Count > 0 ? parts[0] : 0;
        Minor = parts.Count > 1 ? parts[1] : 0;
        Patch = parts.Count > 2 ? parts[2] : 0;
    }

    public SemanticVersion(int major, int minor, int patch = 0, string? raw = null)
    {
        Major = Math.Max(0, major);
        Minor = Math.Max(0, minor);
        Patch = Math.Max(0, patch);
        Raw = raw ?? $"{Major}.{Minor}.{Patch}";
    }

    public string MajorMinor => $"{Major}.{Minor}";

    /// <summary>Returns the first contiguous <c>\d+(\.\d+)*</c> sequence; components that overflow <see cref="int"/> are dropped.</summary>
    public static IReadOnlyList<int> ExtractNumericComponents(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsAsciiDigit(text[i])) { i++; continue; }
            var end = i;
            while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.')) end++;
            var numbers = new List<int>();
            foreach (var piece in text[i..end].Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(piece, out var n)) numbers.Add(n);
            }
            if (numbers.Count > 0) return numbers;
            i = end;
        }
        return [];
    }

    public int CompareTo(SemanticVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public bool Equals(SemanticVersion other) => Major == other.Major && Minor == other.Minor && Patch == other.Patch;
    public override bool Equals(object? obj) => obj is SemanticVersion v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch);
    public override string ToString() => string.IsNullOrEmpty(Raw) ? $"{Major}.{Minor}.{Patch}" : Raw;

    public static bool operator ==(SemanticVersion a, SemanticVersion b) => a.Equals(b);
    public static bool operator !=(SemanticVersion a, SemanticVersion b) => !a.Equals(b);
    public static bool operator <(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) >= 0;
}
