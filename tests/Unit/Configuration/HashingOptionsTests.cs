using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class HashingOptionsTests
{
    private static readonly string[] LegacyHashingKeys =
    [
        "hashing.driver", "hashing.bcrypt.rounds", "hashing.bcrypt.verify", "hashing.bcrypt.limit",
        "hashing.argon.memory", "hashing.argon.threads", "hashing.argon.time", "hashing.argon.verify",
    ];

    [Fact]
    public void UsesPackageDefaultsAndDoesNotSeedLegacyRepositoryKeys()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName);
        var config = new ConfigRepository(options);
        Assert.All(LegacyHashingKeys, key => Assert.False(config.Has(key)));

        Assert.Equal(new HashingOptions(), options.Settings.Get<HashingOptions>());
        Assert.Equal(new BcryptOptions(), options.Settings.Get<BcryptOptions>());
        Assert.Equal(new ArgonOptions(), options.Settings.Get<ArgonOptions>());
    }

    [Fact]
    public async Task LoadsCustomHashingSettingsFromEnvironment()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nHASH_DRIVER=argon2id\nHASH_VERIFY=false\nBCRYPT_ROUNDS=10\nBCRYPT_LIMIT=72\nARGON_MEMORY=32768\nARGON_THREADS=2\nARGON_TIME=3\n", token);

        var options = ApplicationOptions.Load(fixture.PathName);
        var hashing = options.Settings.Get<HashingOptions>();
        var bcrypt = options.Settings.Get<BcryptOptions>();
        var argon = options.Settings.Get<ArgonOptions>();

        Assert.Equal(("argon2id", false), (hashing.Driver, hashing.Verify));
        Assert.Equal((10, (bool?)null, (int?)72), (bcrypt.Rounds, bcrypt.Verify, bcrypt.Limit));
        Assert.Equal((32768, 2, 3, (bool?)null), (argon.Memory, argon.Threads, argon.Time, argon.Verify));

        using var argonFixture = new Fixture();
        await File.AppendAllTextAsync(argonFixture.PathName, "\nHASH_DRIVER=argon2i\n", token);
        Assert.Equal("argon2i", ApplicationOptions.Load(argonFixture.PathName).Settings.Get<HashingOptions>().Driver);
    }

    [Theory]
    [InlineData("HASH_DRIVER=md5", "HASH_DRIVER names a driver that no installed package registers. Registered: argon, argon2i, argon2id, bcrypt.")]
    [InlineData("HASH_VERIFY=maybe", "HASH_VERIFY must be true or false.")]
    [InlineData("BCRYPT_ROUNDS=3", "BCRYPT_ROUNDS")]
    [InlineData("BCRYPT_ROUNDS=32", "BCRYPT_ROUNDS")]
    [InlineData("BCRYPT_ROUNDS=abc", "BCRYPT_ROUNDS must be a whole number.")]
    [InlineData("BCRYPT_LIMIT=0", "BCRYPT_LIMIT")]
    [InlineData("BCRYPT_LIMIT=-5", "BCRYPT_LIMIT")]
    [InlineData("BCRYPT_LIMIT=abc", "BCRYPT_LIMIT must be a whole number.")]
    [InlineData("ARGON_MEMORY=0", "ARGON_MEMORY")]
    [InlineData("ARGON_THREADS=0", "ARGON_THREADS")]
    [InlineData("ARGON_TIME=0", "ARGON_TIME")]
    [InlineData("ARGON_MEMORY=2097153", "ARGON_MEMORY")]
    [InlineData("ARGON_THREADS=65", "ARGON_THREADS")]
    [InlineData("ARGON_TIME=101", "ARGON_TIME")]
    public async Task RejectsInvalidHashingEnvironmentSettings(string line, string expectedMessage)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\n" + line + "\n", token);
        var options = ApplicationOptions.Load(fixture.PathName);
        var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            var services = new ServiceCollection();
            var config = new ConfigurationServiceProvider(options);
            config.Register(services);
            new HashingServiceProvider().Register(services);
            new BcryptHashingServiceProvider().Register(services);
            new Argon2HashingServiceProvider().Register(services);

            var provider = services.BuildServiceProvider();
            await using (provider.ConfigureAwait(false))
                await config.BootAsync(provider, token).ConfigureAwait(false);
        });
        Assert.Equal(expectedMessage, error.Message);
    }

    [Theory]
    [InlineData("Host=db;Username=user;Password=demoSecret", "***")]
    [InlineData("ghp_secretToken123", "***")]
    [InlineData("bcrypt", "bcrypt")]
    public async Task ConfigShowMasksUnknownHashDriverValuesAndKeepsKnownOnes(string driver, string expectedDisplay)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, $"\nHASH_DRIVER={driver}\n", token);

        var shown = await CookieOptionsTests.ShowSectionAsync(fixture.Root, "hashing", token);
        Assert.Contains($"HASH_DRIVER={expectedDisplay}", shown, StringComparison.Ordinal);
        if (expectedDisplay == "***")
            Assert.DoesNotContain(driver, shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigShowKeepsCustomRegisteredHashDriverVisible()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nHASH_DRIVER=acme\n", token);

        var shown = await CookieOptionsTests.ShowSectionAsync(fixture.Root, "hashing", token, [new AcmeHasherProvider()]);
        Assert.Contains("HASH_DRIVER=acme", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HandComposedHostWithOptionsInstanceAppliesSettingsAndSafeDefaultsWithoutSettings()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nBCRYPT_ROUNDS=13\nCOOKIE_SAME_SITE=strict\nCOOKIE_PATH=/app\n", token);
        var options = ApplicationOptions.Load(fixture.PathName);

        var services = new ServiceCollection().AddSingleton(options);
        new HashingServiceProvider().Register(services);
        new BcryptHashingServiceProvider().Register(services);
        new HttpServiceProvider(null).Register(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Equal(13, provider.GetRequiredService<BcryptOptions>().Rounds);
        var cookie = scope.ServiceProvider.GetRequiredService<ICookieJar>().Make("sid", "1");
        Assert.Equal((false, SameSiteMode.Strict, "/app"), (cookie.Secure, cookie.SameSite, cookie.Path));

        var bare = new ServiceCollection();
        new HttpServiceProvider(null).Register(bare);
        using var bareProvider = bare.BuildServiceProvider();
        using var bareScope = bareProvider.CreateScope();
        var bareCookie = bareScope.ServiceProvider.GetRequiredService<ICookieJar>().Make("sid", "1");
        Assert.Equal((true, SameSiteMode.Lax, "/"), (bareCookie.Secure, bareCookie.SameSite, bareCookie.Path));
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("production", true)]
    public void AHostWithOnlyTheStoreTakesTheCookieDefaultFromItsEnvironment(string environment, bool secure)
    {
        var services = new ServiceCollection().AddSingleton(new SettingsStore(
            new Dictionary<string, string> { ["APP_ENV"] = environment, ["COOKIE_PATH"] = "/app" }));
        new HttpServiceProvider(null).Register(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var cookie = scope.ServiceProvider.GetRequiredService<ICookieJar>().Make("sid", "1");
        Assert.Equal((secure, "/app"), (cookie.Secure, cookie.Path));
    }

    private sealed class AcmeHasherProvider : IServiceProviderModule
    {
        public void Register(IServiceCollection services) =>
            services.AddKeyedSingleton<IHasher>("acme", static (_, _) => new HashFake());
    }
}
