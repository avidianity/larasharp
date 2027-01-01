using Larasharp.Framework.Testing.Runner.Cli;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class ShardSpecTests
{
    [Theory]
    [InlineData("1/1", 1, 1)]
    [InlineData("1/4", 1, 4)]
    [InlineData("4/4", 4, 4)]
    [InlineData("12/20", 12, 20)]
    public void TryParseAcceptsValidSpecifications(string raw, int expectedIndex, int expectedCount)
    {
        var ok = ShardSpec.TryParse(raw, out var spec, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(expectedIndex, spec.Index);
        Assert.Equal(expectedCount, spec.Count);
        Assert.Equal(raw, spec.ToString());
    }

    [Fact]
    public void TryParseRejectsInvalidSpecifications()
    {
        string?[] invalid = [null, "", "   ", "1", "/4", "1/", "1/2/3", "a/4", "1/b", "-1/4", "0/4", "1/0", "5/4"];

        foreach (var raw in invalid)
        {
            var ok = ShardSpec.TryParse(raw, out _, out var error);
            Assert.False(ok);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }
}
