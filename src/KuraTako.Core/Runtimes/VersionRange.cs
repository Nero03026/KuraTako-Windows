using KuraTako.Core.Models;

namespace KuraTako.Core.Runtimes;

/// <summary>Whose rules a version constraint follows: they read some constraints differently.</summary>
public enum VersionSyntax
{
    /// <summary>
    /// npm's semver ranges (<c>package.json</c> <c>engines</c>), which version files such as <c>.nvmrc</c> also follow for a
    /// plain version: <c>22</c> means any 22.x, and <c>~8.1</c> means 8.1.x.
    /// </summary>
    Npm,

    /// <summary>
    /// Composer's constraints (<c>composer.json</c>): a version without an operator is exact (<c>8.1</c> is 8.1.0 only),
    /// and <c>~8.1</c> means at least 8.1 and below 9.
    /// </summary>
    Composer,
}

/// <summary>
/// A set of versions a project accepts, parsed from npm or Composer syntax: alternatives (<c>||</c>, Composer's
/// <c>|</c>) of conditions that must all hold (separated by spaces, or Composer's commas). Pre-release tags and
/// Composer's stability flags (<c>@dev</c>) are ignored: only releases are installed.
/// </summary>
public sealed class VersionRange
{
    private enum Kind { AtLeast, Above, AtMost, Below, Exactly, Not, Outside, LongTermSupport }

    private readonly record struct Condition(Kind Kind, SemanticVersion Version, SemanticVersion Upper = default)
    {
        public bool Matches(SemanticVersion v) => Kind switch
        {
            Kind.AtLeast => v >= Version,
            Kind.Above => v > Version,
            Kind.AtMost => v <= Version,
            Kind.Below => v < Version,
            Kind.Exactly => v == Version,
            Kind.Not => v != Version,
            Kind.Outside => v < Version || v >= Upper,
            // Even major versions from 4 on become Node.js LTS lines.
            Kind.LongTermSupport => v.Major >= 4 && v.Major % 2 == 0,
            _ => false,
        };
    }

    /// <summary>A version as a constraint writes it: missing or wildcard parts are null (<c>8</c>, <c>8.1.*</c>, <c>*</c>).</summary>
    private readonly record struct Partial(int? Major, int? Minor, int? Patch, bool HasWildcard)
    {
        public int Count => Major is null ? 0 : Minor is null ? 1 : Patch is null ? 2 : 3;
        public SemanticVersion Lower => new(Major ?? 0, Minor ?? 0, Patch ?? 0);

        /// <summary>The first version past what it names: 8 → 9.0.0, 8.1 → 8.2.0, 8.1.2 → 8.1.3.</summary>
        public SemanticVersion Next => Count switch
        {
            1 => new SemanticVersion(Major!.Value + 1, 0, 0),
            2 => new SemanticVersion(Major!.Value, Minor!.Value + 1, 0),
            _ => new SemanticVersion(Major ?? 0, Minor ?? 0, (Patch ?? 0) + 1),
        };
    }

    private readonly IReadOnlyList<IReadOnlyList<Condition>> _alternatives;

    private VersionRange(IReadOnlyList<IReadOnlyList<Condition>> alternatives) => _alternatives = alternatives;

    /// <summary>Every version.</summary>
    public static VersionRange Any { get; } = new([[]]);

    /// <summary>Node.js LTS lines (<c>lts/*</c>): the even major versions.</summary>
    public static VersionRange LongTermSupport { get; } = new([[new Condition(Kind.LongTermSupport, default)]]);

    public bool Contains(SemanticVersion version) => _alternatives.Any(all => all.All(c => c.Matches(version)));

    /// <summary>Null when the text isn't a constraint this understands (a branch such as <c>dev-main</c>, a typo).</summary>
    public static VersionRange? Parse(string? text, VersionSyntax syntax)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return syntax == VersionSyntax.Npm ? Any : null;

        List<IReadOnlyList<Condition>> alternatives = [];
        foreach (var alternative in text.Replace("||", "|", StringComparison.Ordinal).Split('|'))
        {
            var tokens = alternative.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                if (syntax == VersionSyntax.Composer) return null;
                alternatives.Add([]);
                continue;
            }

            List<Condition> conditions = [];
            for (var i = 0; i < tokens.Length; i++)
            {
                if (i + 2 < tokens.Length && tokens[i + 1] == "-")
                {
                    if (!AddHyphenRange(tokens[i], tokens[i + 2], conditions)) return null;
                    i += 2;
                    continue;
                }
                var token = tokens[i];
                // ">= 8.1": an operator written apart from its version.
                if (IsOperator(token) && i + 1 < tokens.Length) token += tokens[++i];
                if (!AddCondition(token, syntax, conditions)) return null;
            }
            alternatives.Add(conditions);
        }
        return new VersionRange(alternatives);
    }

    private static readonly string[] Operators = [">=", "<=", "<>", "!=", "==", "~>", ">", "<", "=", "^", "~"];

    private static bool IsOperator(string token) => Operators.Contains(token, StringComparer.Ordinal);

    private static bool AddCondition(string token, VersionSyntax syntax, List<Condition> conditions)
    {
        var op = Operators.FirstOrDefault(o => token.StartsWith(o, StringComparison.Ordinal)) ?? string.Empty;
        if (!TryParsePartial(token[op.Length..], out var p)) return false;
        var npm = syntax == VersionSyntax.Npm;

        if (p.Count == 0)
        {
            // "*" alone: any version, unless an operator excludes everything.
            return op is "" or "=" or "==" or ">=" or "<=" or "^" or "~" or "~>";
        }

        switch (op)
        {
            case "" or "=" or "==":
                if (p.Count == 3) conditions.Add(new(Kind.Exactly, p.Lower));
                else if (npm || p.HasWildcard) AddBetween(p.Lower, p.Next, conditions);
                else conditions.Add(new(Kind.Exactly, p.Lower));
                return true;
            case ">=":
                conditions.Add(new(Kind.AtLeast, p.Lower));
                return true;
            case "<":
                conditions.Add(new(Kind.Below, p.Lower));
                return true;
            case ">":
                // npm: >8 means 9.0.0 or later; Composer fills the missing parts with zeros.
                conditions.Add(npm && p.Count < 3 ? new(Kind.AtLeast, p.Next) : new(Kind.Above, p.Lower));
                return true;
            case "<=":
                conditions.Add(npm && p.Count < 3 ? new(Kind.Below, p.Next) : new(Kind.AtMost, p.Lower));
                return true;
            case "!=" or "<>":
                conditions.Add(p.HasWildcard || (npm && p.Count < 3) ? new(Kind.Outside, p.Lower, p.Next) : new(Kind.Not, p.Lower));
                return true;
            case "~" or "~>":
                var tildeUpper = p.Count switch
                {
                    3 => new SemanticVersion(p.Major!.Value, p.Minor!.Value + 1, 0),
                    2 when npm => new SemanticVersion(p.Major!.Value, p.Minor!.Value + 1, 0),
                    _ => new SemanticVersion(p.Major!.Value + 1, 0, 0),
                };
                AddBetween(p.Lower, tildeUpper, conditions);
                return true;
            case "^":
                // Up to the next change of the first non-zero part: ^8.1 → <9, ^0.3 → <0.4, ^0.0.3 → <0.0.4.
                var caretUpper = p.Major > 0 ? new SemanticVersion(p.Major.Value + 1, 0, 0)
                    : p.Count == 1 ? new SemanticVersion(1, 0, 0)
                    : p.Minor > 0 ? new SemanticVersion(0, p.Minor.Value + 1, 0)
                    : p.Count == 2 ? new SemanticVersion(0, 1, 0)
                    : new SemanticVersion(0, 0, p.Patch!.Value + 1);
                AddBetween(p.Lower, caretUpper, conditions);
                return true;
            default:
                return false;
        }
    }

    /// <summary><c>8.1 - 8.3</c>: from the first, up to and including the second (all of 8.3.x when it is partial).</summary>
    private static bool AddHyphenRange(string from, string to, List<Condition> conditions)
    {
        if (!TryParsePartial(from, out var low) || !TryParsePartial(to, out var high)) return false;
        if (low.Count > 0) conditions.Add(new(Kind.AtLeast, low.Lower));
        if (high.Count == 3) conditions.Add(new(Kind.AtMost, high.Lower));
        else if (high.Count > 0) conditions.Add(new(Kind.Below, high.Next));
        return true;
    }

    private static void AddBetween(SemanticVersion lower, SemanticVersion upper, List<Condition> conditions)
    {
        conditions.Add(new(Kind.AtLeast, lower));
        conditions.Add(new(Kind.Below, upper));
    }

    private static bool TryParsePartial(string text, out Partial partial)
    {
        partial = default;
        var t = text.AsSpan().Trim();
        // Composer's stability flag (@dev), build metadata (+…) and a pre-release tag (-beta) don't narrow it for releases.
        if (t.IndexOf('@') is var at and >= 0) t = t[..at];
        if (t.IndexOf('+') is var plus and >= 0) t = t[..plus];
        if (t.Length > 0 && t[0] is 'v' or 'V') t = t[1..];
        if (t.IndexOf('-') is var dash and > 0) t = t[..dash];
        if (t.Length == 0) return false;

        Span<int?> parts = [null, null, null];
        var count = 0;
        var wildcard = false;
        foreach (var range in t.Split('.'))
        {
            var part = t[range];
            if (count == 4) return false;
            if (part is "x" or "X" or "*") wildcard = true;
            else if (wildcard || part.Length == 0 || part.ContainsAnyExceptInRange('0', '9') || !int.TryParse(part, out var n)) return false;
            // Composer allows a fourth part (8.1.0.0); it never matters for PHP or Node.js releases.
            else if (count < 3) parts[count] = n;
            count++;
        }
        partial = new Partial(parts[0], parts[0] is null ? null : parts[1], parts[1] is null ? null : parts[2], wildcard);
        return true;
    }
}
