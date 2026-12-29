using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;

namespace KuraTako.Core.Tests;

public class VersionRangeTests
{
    [Fact]
    public void AgreesWithComposerAndNpm()
    {
        var rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "VersionRangeOracle.txt")).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        var versions = rows[0][1].Split(' ').Select(v => new SemanticVersion(v)).ToArray();
        Assert.Equal(301, rows.Count);
        Assert.All(rows.Skip(1), r => Assert.Equal((r[1], r[2]), (r[1], string.Concat(versions.Select(v => VersionRange.Parse(r[1], r[0] == "npm" ? VersionSyntax.Npm : VersionSyntax.Composer)!.Contains(v) ? '1' : '0')))));
    }

    [Theory]
    // A partial version is every release under it; a full one is exact.
    [InlineData("22", "22.0.0 22.11.0", "21.9.9 23.0.0")]
    [InlineData("v22.11.0", "22.11.0", "22.11.1 22.10.0")]
    [InlineData("=22.11", "22.11.0 22.11.9", "22.12.0")]
    [InlineData("22.x", "22.0.0 22.99.1", "23.0.0")]
    [InlineData("22.*", "22.3.0", "21.0.0")]
    [InlineData("*", "0.10.48 26.0.0", "")]
    [InlineData("", "18.0.0", "")]
    [InlineData(">=18", "18.0.0 26.1.0", "17.9.0")]
    [InlineData(">= 18.17.0 <21", "18.17.0 20.18.1", "18.16.0 21.0.0")]
    [InlineData(">20", "21.0.0", "20.5.0")]
    [InlineData("<=20", "20.9.0", "21.0.0")]
    [InlineData(">20.1.2", "20.1.3", "20.1.2")]
    [InlineData("^20.9.0", "20.9.0 20.20.0", "20.8.0 21.0.0")]
    [InlineData("^0.10", "0.10.48", "0.11.0 0.9.0")]
    [InlineData("^0.0.3", "0.0.3", "0.0.4")]
    [InlineData("~20.1", "20.1.0 20.1.5", "20.2.0")]
    [InlineData("~20", "20.9.0", "21.0.0")]
    [InlineData("18.x || 20.x", "18.1.0 20.5.0", "19.0.0 22.0.0")]
    [InlineData("20 - 22", "20.0.0 22.11.0", "19.9.0 23.0.0")]
    [InlineData("18.0.0 - 20.1.0", "20.1.0", "20.1.1")]
    [InlineData(">=20.0.0-rc.1", "20.0.0", "19.9.0")]
    public void ReadsNpmRanges(string range, string inside, string outside) => AssertRange(range, VersionSyntax.Npm, inside, outside);

    [Theory]
    [InlineData("^8.1", "8.1.0 8.4.10", "8.0.30 9.0.0")]
    [InlineData("~8.1", "8.1.0 8.4.0", "8.0.0 9.0.0")]
    [InlineData("~8.1.0", "8.1.5", "8.2.0")]
    [InlineData(">=8.1,<8.4", "8.1.0 8.3.9", "8.0.9 8.4.0")]
    [InlineData(">=8.1 <8.4", "8.3.9", "8.4.0")]
    [InlineData("^7.4|^8.0", "7.4.33 8.3.0", "7.3.0 9.0.0")]
    [InlineData("^7.4 || ^8.0", "8.0.0", "7.3.33")]
    [InlineData("8.2.*", "8.2.0 8.2.20", "8.3.0")]
    // Composer reads a version without an operator as exact, missing parts as zeros.
    [InlineData("8.2", "8.2.0", "8.2.5")]
    [InlineData(">8.1", "8.1.1", "8.1.0")]
    [InlineData("<=8.1", "8.1.0", "8.1.1")]
    [InlineData("!=8.1.0", "8.1.1", "8.1.0")]
    [InlineData("8.1 - 8.3", "8.1.0 8.3.30", "8.4.0")]
    [InlineData(">=8.2@dev", "8.2.0", "8.1.0")]
    [InlineData("^8.2-dev", "8.2.0", "8.1.0")]
    public void ReadsComposerConstraints(string range, string inside, string outside) => AssertRange(range, VersionSyntax.Composer, inside, outside);

    [Theory]
    [InlineData("dev-main", VersionSyntax.Composer)]
    [InlineData("", VersionSyntax.Composer)]
    [InlineData("8.x.1", VersionSyntax.Npm)]
    [InlineData("latest-lts", VersionSyntax.Npm)]
    [InlineData("^", VersionSyntax.Npm)]
    public void RejectsWhatIsNotAConstraint(string text, VersionSyntax syntax) => Assert.Null(VersionRange.Parse(text, syntax));

    private static void AssertRange(string text, VersionSyntax syntax, string inside, string outside)
    {
        var range = VersionRange.Parse(text, syntax);
        Assert.NotNull(range);
        foreach (var v in Versions(inside)) Assert.True(range.Contains(v), $"{text} should contain {v}");
        foreach (var v in Versions(outside)) Assert.False(range.Contains(v), $"{text} should not contain {v}");
    }

    private static IEnumerable<SemanticVersion> Versions(string list) =>
        list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => new SemanticVersion(v));
}
