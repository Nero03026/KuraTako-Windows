using KuraTako.Core.Models;

namespace KuraTako.Core.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("8.4", "8.4.0")]
    [InlineData("foo.bar 1.2.3", "1.2.3")]
    [InlineData(@"C:\Program Files\MySQL\MySQL Server 8.4\bin\mysqld.exe  Ver 8.4.3 for Win64", "8.4")]
    [InlineData("99999999999999999999.1", "1")]
    public void ParsesLeniently(string raw, string expected) =>
        Assert.Equal(new SemanticVersion(expected), new SemanticVersion(raw));

    [Fact]
    public void RawDoesNotAffectEqualityOrHash()
    {
        var a = new SemanticVersion("8.4");
        var b = new SemanticVersion("8.4.0");
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a < b);
        Assert.False(b < a);
    }

    [Fact]
    public void StrictTotalOrder()
    {
        var rng = new Random(20261218);
        for (var trial = 0; trial < 400; trial++)
        {
            var x = new SemanticVersion(RandomVersion(rng));
            var y = new SemanticVersion(RandomVersion(rng));
            var z = new SemanticVersion(RandomVersion(rng));

            var xCopy = x;
            Assert.False(x < xCopy);
            if (x < y) Assert.False(y < x);
            if (x < y && y < z) Assert.True(x < z);
            var count = (x < y ? 1 : 0) + (y < x ? 1 : 0) + (x == y ? 1 : 0);
            Assert.True(count == 1, $"Trichotomy failed for {x.Raw} vs {y.Raw}");
            if (x == y) Assert.Equal(x.GetHashCode(), y.GetHashCode());
        }
    }

    private static string RandomVersion(Random rng) => rng.Next(4) switch
    {
        0 => $"{rng.Next(3)}",
        1 => $"{rng.Next(3)}.{rng.Next(3)}",
        2 => $"v{rng.Next(3)}.{rng.Next(3)}.{rng.Next(3)}-beta",
        _ => $"Ver {rng.Next(3)}.{rng.Next(3)}.0",
    };
}
