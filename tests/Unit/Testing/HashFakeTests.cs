using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Unit.Hashing;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class HashFakeTests
{
    [Fact]
    public void BehavesLikeADriverWithoutALibrary()
    {
        var fake = new HashFake();
        var hash = HashAssertions.AssertRoundTripAndTamperRejection(fake, "secret", "$fake$");

        Assert.NotEqual(hash, fake.Make("secret"));
        Assert.DoesNotContain("secret", hash, StringComparison.Ordinal);
        Assert.Equal("fake", fake.Info(hash).AlgorithmName);
        Assert.False(fake.NeedsRehash(hash));

        Assert.False(fake.Info("other").IsKnown);
        Assert.False(fake.IsHashed(null!));
        Assert.True(fake.NeedsRehash("other"));
        Assert.False(fake.Check("secret", "other", new HashParameters { Verify = false }));
        Assert.Throws<InvalidOperationException>(() => fake.Check("secret", "other"));
    }

    [Fact]
    public async Task TestApplicationUsesTheFakeUntilTheTestSelectsADriver()
    {
        await using (var app = TestApplication.Create().Build())
            Assert.IsType<HashFake>(app.Services.GetRequiredService<IHashManager>().Driver());

        await using (var app = TestApplication.Create()
            .WithEnv("HASH_DRIVER", "bcrypt")
            .WithEnv("BCRYPT_ROUNDS", "4")
            .ConfigureServices(new BcryptHashingServiceProvider().Register)
            .Build())
            Assert.Equal("bcrypt", app.Services.GetRequiredService<IHashManager>().Name);

        var error = Assert.Throws<InvalidDataException>(() =>
            TestApplication.Create().WithEnv("HASH_DRIVER", "bcrypt").Build());
        Assert.Equal("HASH_DRIVER=bcrypt needs the package Larasharp.Hashing.Bcrypt.", error.Message);
    }

    [Fact]
    public void ConfigurationRefusesTheFake()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(
            fixture.PathName, new Dictionary<string, string>(StringComparer.Ordinal) { ["HASH_DRIVER"] = "fake" });
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new HashingServiceProvider().Register(services);
        new BcryptHashingServiceProvider().Register(services);
        new Argon2HashingServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var error = Assert.ThrowsAny<InvalidDataException>(() => options.Settings.Get<HashingOptions>().Check(provider));
        Assert.Contains("HASH_DRIVER", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("COOKIE_SAME_SITE", "none", "COOKIE_SAME_SITE")]
    [InlineData("RATE_LIMIT_PER_MINUTE", "", "RATE_LIMIT_PER_MINUTE")]
    [InlineData("HASH_DRIVER", "ghp_secretToken123", "HASH_DRIVER")]
    public async Task TestApplicationRunsSettingsChecksForDiAndHttpHosts(string key, string value, string expectedSetting)
    {
        var diError = Assert.Throws<InvalidDataException>(() => TestApplication.Create().WithEnv(key, value).Build());
        Assert.Contains(expectedSetting, diError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_secretToken123", diError.Message, StringComparison.Ordinal);

        var httpError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            TestApplication.Create().WithEnv(key, value).BuildHttpAsync(TestContext.Current.CancellationToken));
        Assert.Contains(expectedSetting, httpError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_secretToken123", httpError.Message, StringComparison.Ordinal);
    }
}
