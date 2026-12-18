namespace KuraTako.Core.Engines;

/// <summary>
/// Every user-supplied value (username, password, instance name) written into a config file,
/// connection URL or terminal command must go through one of these. For launching processes,
/// pass arguments via <c>ProcessStartInfo.ArgumentList</c> instead of building a command line.
/// </summary>
public static class SafeFormat
{
    /// <summary>Removes CR, LF and NUL so a value cannot start a new config line or command.</summary>
    public static string StripLineBreaks(string value) =>
        value.Replace("\r", string.Empty).Replace("\n", string.Empty).Replace("\0", string.Empty);

    /// <summary>RFC 3986 userinfo encoding: everything except unreserved characters is percent-encoded.</summary>
    public static string PercentEncodeUserInfo(string value) => Uri.EscapeDataString(value);

    /// <summary>For values inside double quotes in my.ini / postgresql.conf / redis.conf / YAML.</summary>
    public static string EscapeDoubleQuotedConfig(string value) =>
        StripLineBreaks(value).Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>
    /// PowerShell single-quoted literal: no variable or subexpression expansion; a quote is escaped by doubling.
    /// PowerShell also treats the typographic quotes ‘ ’ ‚ ‛ as single quotes, so those are doubled too.
    /// </summary>
    public static string PowerShellQuote(string value)
    {
        var cleaned = StripLineBreaks(value);
        var sb = new System.Text.StringBuilder(cleaned.Length + 2).Append('\'');
        foreach (var ch in cleaned)
        {
            if (ch is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(ch);
            sb.Append(ch);
        }
        return sb.Append('\'').ToString();
    }
}
