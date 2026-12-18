using KuraTako.Core.Engines;

namespace KuraTako.Core.Tests;

public class SafeFormatTests
{
    public static TheoryData<string> NastyValues =>
    [
        "plain", "p@ss:w/rd?#[]", "it's", "‘smart’ quotes", "$(Remove-Item C:\\)", "`$env:PATH`",
        "line1\nline2", "cr\rlf", "nul\0byte", "\"quoted\"", "back\\slash", "密碼123", "",
    ];

    [Theory]
    [MemberData(nameof(NastyValues))]
    public void PercentEncodingRoundTripsAndHasNoDelimiters(string value)
    {
        var encoded = SafeFormat.PercentEncodeUserInfo(value);
        Assert.Equal(value, Uri.UnescapeDataString(encoded));
        Assert.DoesNotContain(encoded, c => c is ':' or '@' or '/' or '?' or '#');
    }

    [Theory]
    [MemberData(nameof(NastyValues))]
    public void PowerShellQuoteIsASingleLiteral(string value)
    {
        var quoted = SafeFormat.PowerShellQuote(value);
        Assert.StartsWith("'", quoted);
        Assert.EndsWith("'", quoted);
        Assert.DoesNotContain('\n', quoted);
        Assert.DoesNotContain('\r', quoted);

        // Inside the outer quotes every single-quote-like character must come in pairs.
        var inner = quoted[1..^1];
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] is not ('\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')) continue;
            Assert.True(i + 1 < inner.Length && inner[i + 1] == inner[i], $"Unpaired quote in {quoted}");
            i++;
        }
    }

    [Theory]
    [MemberData(nameof(NastyValues))]
    public void DoubleQuotedConfigCannotBreakOut(string value)
    {
        var escaped = SafeFormat.EscapeDoubleQuotedConfig(value);
        Assert.DoesNotContain('\n', escaped);
        Assert.DoesNotContain('\r', escaped);
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] == '\\') { i++; continue; }
            Assert.NotEqual('"', escaped[i]);
        }
    }
}
