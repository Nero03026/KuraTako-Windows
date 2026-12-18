using System.Text;
using KuraTako.Core.Protocols;

namespace KuraTako.Core.Tests;

/// <summary>
/// Lightweight deterministic property-based testing runner with automatic shrinking (zero external NuGet deps).
/// Every failing property shrinks toward a minimal counterexample and reports the seed for exact reproduction.
/// </summary>
internal static class Prop
{
    public const int DefaultTrials = 250;

    public static void ForAll<T>(Func<Random, T> gen, Action<T> property, Func<T, IEnumerable<T>>? shrink = null,
        int trials = DefaultTrials, int seed = 20261218)
    {
        var rng = new Random(seed);
        for (var i = 0; i < trials; i++)
        {
            var sample = gen(rng);
            try { property(sample); }
            catch (Exception ex)
            {
                var (minimal, minEx, steps) = Shrink(sample, ex, property, shrink);
                throw new Xunit.Sdk.XunitException(
                    $"Property falsified on trial {i + 1}/{trials} (seed={seed}, shrunk {steps} step(s)).\n" +
                    $"Counterexample: {FormatValue(minimal)}\nFailure: {minEx.Message}", minEx);
            }
        }
    }

    public static async Task ForAllAsync<T>(Func<Random, T> gen, Func<T, Task> property, Func<T, IEnumerable<T>>? shrink = null,
        int trials = 100, int seed = 20261218)
    {
        var rng = new Random(seed);
        for (var i = 0; i < trials; i++)
        {
            var sample = gen(rng);
            try { await property(sample); }
            catch (Exception ex)
            {
                var (minimal, minEx, steps) = await ShrinkAsync(sample, ex, property, shrink);
                throw new Xunit.Sdk.XunitException(
                    $"Async property falsified on trial {i + 1}/{trials} (seed={seed}, shrunk {steps} step(s)).\n" +
                    $"Counterexample: {FormatValue(minimal)}\nFailure: {minEx.Message}", minEx);
            }
        }
    }

    private static (T Value, Exception Ex, int Steps) Shrink<T>(T current, Exception currentEx, Action<T> prop, Func<T, IEnumerable<T>>? shrink)
    {
        if (shrink is null) return (current, currentEx, 0);
        var steps = 0;
        while (steps < 64)
        {
            var shrunk = false;
            foreach (var candidate in shrink(current))
            {
                try { prop(candidate); }
                catch (Exception ex) { current = candidate; currentEx = ex; steps++; shrunk = true; break; }
            }
            if (!shrunk) break;
        }
        return (current, currentEx, steps);
    }

    private static async Task<(T Value, Exception Ex, int Steps)> ShrinkAsync<T>(T current, Exception currentEx, Func<T, Task> prop, Func<T, IEnumerable<T>>? shrink)
    {
        if (shrink is null) return (current, currentEx, 0);
        var steps = 0;
        while (steps < 32)
        {
            var shrunk = false;
            foreach (var candidate in shrink(current))
            {
                try { await prop(candidate); }
                catch (Exception ex) { current = candidate; currentEx = ex; steps++; shrunk = true; break; }
            }
            if (!shrunk) break;
        }
        return (current, currentEx, steps);
    }

    public static IEnumerable<string> ShrinkString(string s)
    {
        if (s.Length == 0) yield break;
        yield return string.Empty;
        if (s.Length > 1) yield return s[..(s.Length / 2)];
        if (s.Length > 1) yield return s[(s.Length / 2)..];
        for (var i = 0; i < Math.Min(s.Length, 16); i++) yield return s.Remove(i, 1);
    }

    public static IEnumerable<byte[]> ShrinkBytes(byte[] b)
    {
        if (b.Length == 0) yield break;
        if (b.Length > 1) yield return b[..(b.Length / 2)];
        for (var i = 0; i < Math.Min(b.Length, 16); i++)
        {
            var copy = new byte[b.Length - 1];
            Array.Copy(b, 0, copy, 0, i);
            Array.Copy(b, i + 1, copy, i, b.Length - i - 1);
            yield return copy;
        }
    }

    private static string FormatValue<T>(T value) => value switch
    {
        byte[] bytes => $"byte[{bytes.Length}] [{Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 32)))}]",
        string s => $"\"{s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0")}\"",
        _ => value?.ToString() ?? "<null>",
    };
}

internal static class Gen
{
    private static readonly char[] NastyChars =
    [
        'a', 'Z', '0', ' ', '.', '-', '_', '/', '\\', ':', '"', '\'', '\u2018', '\u2019', '\u201A', '\u201B',
        '$', '`', ';', '|', '&', '(', ')', '@', '#', '?', '*', '<', '>', '\r', '\n', '\t', '\0', '\u0001',
        '\u007F', '\u0085', '\u2028', '\u2029', '中', '文', '資', '料', '庫',
    ];

    public static string NastyString(Random rng, int maxLen = 40)
    {
        var len = rng.Next(0, maxLen + 1);
        var sb = new StringBuilder(len);
        for (var i = 0; i < len; i++) sb.Append(NastyChars[rng.Next(NastyChars.Length)]);
        return sb.ToString();
    }

    public static string SafeText(Random rng, int maxLen = 30)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 _-./中文測試";
        var len = rng.Next(0, maxLen + 1);
        var sb = new StringBuilder(len);
        for (var i = 0; i < len; i++) sb.Append(alphabet[rng.Next(alphabet.Length)]);
        return sb.ToString();
    }

    public static byte[] Bytes(Random rng, int maxLen = 128)
    {
        var buf = new byte[rng.Next(0, maxLen + 1)];
        rng.NextBytes(buf);
        return buf;
    }

    public static BsonDocument BsonDoc(Random rng, int maxDepth = 3)
    {
        var doc = new BsonDocument();
        var count = rng.Next(0, 6);
        for (var i = 0; i < count; i++)
        {
            var key = $"k{i}_" + SafeText(rng, 8).Replace('\0', '_');
            doc.Add(key, BsonValue(rng, maxDepth));
        }
        return doc;
    }

    private static object? BsonValue(Random rng, int depth) => rng.Next(depth > 0 ? 8 : 6) switch
    {
        0 => null,
        1 => rng.Next(2) == 0,
        2 => rng.Next(int.MinValue, int.MaxValue),
        3 => ((long)rng.Next() << 32) | (uint)rng.Next(),
        4 => Math.Round((rng.NextDouble() - 0.5) * 1e6, 4),
        5 => SafeText(rng, 24),
        6 => BsonDoc(rng, depth - 1),
        _ => Enumerable.Range(0, rng.Next(0, 4)).Select(_ => BsonValue(rng, depth - 1)).ToList(),
    };
}
