using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class EnvTests
{
    [Fact]
    public void WrongValuesNameTheVariableAndTheProblem()
    {
        var env = Read("maybe");
        Assert.Equal("SAMPLE is required.", Error(() => Read(" ").Required("SAMPLE")));
        Assert.Equal("SAMPLE is required.", Error(() => Read(" ").RequiredSecret("SAMPLE")));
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
        Assert.False(env.Has("SAMPLE"));
        Assert.Equal((3, true, DateTimeKind.Utc), (env.Int("SAMPLE", 3), env.Bool("SAMPLE", true), env.Enum("SAMPLE", DateTimeKind.Utc)));
        Assert.Empty(env.Display);
    }

    [Fact]
    public void DisplayNeverHoldsASecret()
    {
        var env = Read("https://user:private@example.test/");
        Assert.True(env.Has("SAMPLE"));
        Assert.Empty(env.Display);
        _ = env.OptionalUri("SAMPLE");
        Assert.Equal("***", env.Display["SAMPLE"]);

        var secret = Read("private");
        _ = secret.String("SAMPLE", "");
        _ = secret.RequiredSecret("SAMPLE");
        _ = secret.String("SAMPLE", "");
        Assert.Equal("***", secret.Display["SAMPLE"]);
    }

    private static Env Read(string value) => new(new Dictionary<string, string> { ["SAMPLE"] = value });

    private static string Error(Func<object?> read) => Assert.Throws<InvalidDataException>(read).Message;
}
