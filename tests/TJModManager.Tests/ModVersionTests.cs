using TJModManager.Core.Versioning;
using Xunit;

namespace TJModManager.Tests;

public class ModVersionTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("2.0", "1.9.9", 1)]
    [InlineData("1.10", "1.9", 1)] // numeric, not lexical
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("V2", "1.9", 1)]
    [InlineData("1.0", "1.0.0", 0)] // missing segments are zero
    [InlineData("1.0.0", "1.0.0-beta", 1)] // release beats pre-release
    [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
    [InlineData("3.8", "3.7.9", 1)]
    public void ComparesAsExpected(string a, string b, int expectedSign)
    {
        var cmp = ModVersion.Parse(a).CompareTo(ModVersion.Parse(b));
        Assert.Equal(expectedSign, Math.Sign(cmp));
    }

    [Fact]
    public void OperatorsWork()
    {
        Assert.True(ModVersion.Parse("1.2") > ModVersion.Parse("1.1"));
        Assert.True(ModVersion.Parse("1.1") < ModVersion.Parse("1.2"));
        Assert.True(ModVersion.Parse("v1.0") >= ModVersion.Parse("1.0.0"));
        Assert.Equal(ModVersion.Parse("1.0"), ModVersion.Parse("v1.0.0"));
    }

    [Fact]
    public void NonNumericFallsBackToStringCompare()
    {
        Assert.True(ModVersion.Parse("final").CompareTo(ModVersion.Parse("beta")) > 0);
        Assert.False(ModVersion.Parse("weird").IsNumeric);
        Assert.True(ModVersion.Parse("1.2.3").IsNumeric);
    }

    [Fact]
    public void EmptyAndNullAreSafe()
    {
        Assert.Equal(string.Empty, ModVersion.Parse(null).Raw);
        Assert.False(ModVersion.Parse("").IsNumeric);
    }
}
