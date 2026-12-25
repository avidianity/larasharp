using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class HashingOptionsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void DefaultsToBcryptAndSeedsConfigRepository()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName);

        Assert.Equal("bcrypt", options.Hashing.Driver);
        Assert.Equal(12, options.Hashing.Bcrypt.Rounds);
        Assert.True(options.Hashing.Bcrypt.Verify);
        Assert.Null(options.Hashing.Bcrypt.Limit);
        Assert.Equal(65536, options.Hashing.Argon.Memory);
        Assert.Equal(1, options.Hashing.Argon.Threads);
        Assert.Equal(4, options.Hashing.Argon.Time);
        Assert.True(options.Hashing.Argon.Verify);

        var config = new ConfigRepository(options);
        Assert.Equal("bcrypt", config.String("hashing.driver"));
        Assert.Equal(12, config.Integer("hashing.bcrypt.rounds"));
        Assert.True(config.Boolean("hashing.bcrypt.verify"));
        Assert.False(config.Has("hashing.bcrypt.limit"));
        Assert.Equal(65536, config.Integer("hashing.argon.memory"));
        Assert.Equal(1, config.Integer("hashing.argon.threads"));
        Assert.Equal(4, config.Integer("hashing.argon.time"));
        Assert.True(config.Boolean("hashing.argon.verify"));
    }

    [Fact]
    public async Task LoadsCustomHashingSettingsFromEnvironment()
    {
        using var fixture = new Fixture();
        await AppendAsync(fixture.PathName, """
            HASH_DRIVER=argon2id
            HASH_VERIFY=false
            BCRYPT_ROUNDS=10
            BCRYPT_LIMIT=72
            ARGON_MEMORY=32768
            ARGON_THREADS=2
            ARGON_TIME=3
            """);

        var options = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal("argon2id", options.Hashing.Driver);
        Assert.Equal(10, options.Hashing.Bcrypt.Rounds);
        Assert.False(options.Hashing.Bcrypt.Verify);
        Assert.Equal(72, options.Hashing.Bcrypt.Limit);
        Assert.Equal(32768, options.Hashing.Argon.Memory);
        Assert.Equal(2, options.Hashing.Argon.Threads);
        Assert.Equal(3, options.Hashing.Argon.Time);
        Assert.False(options.Hashing.Argon.Verify);

        var config = new ConfigRepository(options);
        Assert.Equal("argon2id", config.String("hashing.driver"));
        Assert.Equal(72, config.Integer("hashing.bcrypt.limit"));

        using var argonFixture = new Fixture();
        await AppendAsync(argonFixture.PathName, "HASH_DRIVER=argon2i");
        Assert.Equal("argon2i", ApplicationOptions.Load(argonFixture.PathName).Hashing.Driver);
    }

    [Theory]
    [InlineData("HASH_DRIVER=md5")]
    [InlineData("BCRYPT_ROUNDS=3")]
    [InlineData("BCRYPT_ROUNDS=32")]
    [InlineData("BCRYPT_ROUNDS=abc")]
    [InlineData("BCRYPT_LIMIT=0")]
    [InlineData("HASH_VERIFY=maybe")]
    [InlineData("ARGON_MEMORY=0")]
    [InlineData("ARGON_THREADS=0")]
    [InlineData("ARGON_TIME=0")]
    [InlineData("ARGON_MEMORY=2097153")]
    [InlineData("ARGON_THREADS=65")]
    [InlineData("ARGON_TIME=101")]
    public async Task RejectsInvalidHashingEnvironmentSettings(string line)
    {
        using var fixture = new Fixture();
        await AppendAsync(fixture.PathName, line);
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName));
    }

    private static Task AppendAsync(string path, string lines) =>
        File.AppendAllTextAsync(path, "\n" + lines + "\n", Token);
}
