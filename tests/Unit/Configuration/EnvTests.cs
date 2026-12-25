using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class EnvTests
{
    [Fact]
    public void WrongValuesNameTheVariableAndTheProblem()
    {
        var env = Read("maybe");
        Assert.Equal("SAMPLE must be a whole number.", Error(() => env.Int("SAMPLE", 1)));
        Assert.Equal("SAMPLE must be true or false.", Error(() => env.Bool("SAMPLE", true)));
        Assert.Equal("SAMPLE must be an absolute URL.", Error(() => env.OptionalUri("SAMPLE")));
        Assert.Equal("SAMPLE must be one of: Unspecified, Utc, Local.", Error(() => env.Enum("SAMPLE", DateTimeKind.Utc)));
        Assert.Equal("SAMPLE must be one of: Unspecified, Utc, Local.", Error(() => Read("1").Enum("SAMPLE", DateTimeKind.Utc)));
    }

    [Fact]
    public void EmptyValuesCountAsMissing()
    {
        var env = Read(" ");
        Assert.Null(env.OptionalSecret("SAMPLE"));
        Assert.Equal((3, true, DateTimeKind.Utc), (env.Int("SAMPLE", 3), env.Bool("SAMPLE", true), env.Enum("SAMPLE", DateTimeKind.Utc)));
        Assert.Empty(env.Display);
    }

    [Fact]
    public void DisplayNeverHoldsASecret()
    {
        var env = Read("https://user:private@example.test/");
        Assert.Empty(env.Display);
        _ = env.OptionalUri("SAMPLE");
        Assert.Equal("***", env.Display["SAMPLE"]);

        var secret = Read("private");
        _ = secret.String("SAMPLE", "");
        _ = secret.OptionalSecret("SAMPLE");
        _ = secret.String("SAMPLE", "");
        Assert.Equal("***", secret.Display["SAMPLE"]);
    }

    [Theory]
    [InlineData("mongodb://user:private@db/x")]
    [InlineData("https://private@example.test/")]
    [InlineData("db-1:27017,mongodb://user:private@db-2/x")]
    [InlineData("user:private@db")]
    public void DisplayHidesUserInfoForEveryReader(string value)
    {
        var text = Read(value);
        _ = text.String("SAMPLE", "");
        Assert.Equal("***", text.Display["SAMPLE"]);

        var list = Read(value);
        _ = list.List("SAMPLE");
        Assert.Equal("***", list.Display["SAMPLE"]);
    }

    [Fact]
    public void ListKeepsEmptyEntriesOnlyOnRequest()
    {
        Assert.Equal(["a", "b"], Read("a,,b,").List("SAMPLE"));
        Assert.Equal(["a", "", "b", ""], Read("a,,b,").List("SAMPLE", keepEmpty: true));
    }

    private static Env Read(string value) => new(new Dictionary<string, string> { ["SAMPLE"] = value });

    private static string Error(Func<object?> read) => Assert.Throws<InvalidDataException>(read).Message;
}
