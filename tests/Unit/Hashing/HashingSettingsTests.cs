using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Collections.ObjectModel;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Hashing;

public sealed class HashingSettingsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<string> ShowSectionAsync(string root, string section, IServiceProviderModule[]? packages = null)
    {
        var definition = packages is null
            ? Application.Configure()
            : ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(() => packages);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await definition.CreateConsole(root).RunAsync(["config:show", section], output, error, input: null, Token).ConfigureAwait(false);
        Assert.Equal(0, exit);
        return output.ToString();
    }

    [Fact]
    public async Task ThirdPartyHasherWithOwnSettingsWorksAndMasksSecretsInConfigShow()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nHASH_DRIVER=acme\nACME_COST=7\nACME_PEPPER=super-secret-pepper\n", Token);

        var options = ApplicationOptions.Load(fixture.PathName);
        using var provider = await BootAsync(options,
            new HashingServiceProvider(),
            new BcryptHashingServiceProvider(),
            new Argon2HashingServiceProvider(),
            new AcmeHasherProvider());

        var manager = provider.GetRequiredService<IHashManager>();
        Assert.Equal("acme", manager.Name);
        var hash = manager.Make("secret");
        Assert.Equal("acme:7:super-secret-pepper:secret", hash);
        Assert.True(manager.Check("secret", hash));

        var shown = await ShowSectionAsync(fixture.Root, "hashing", [new AcmeHasherProvider()]);
        Assert.Contains("HASH_DRIVER=acme", shown, StringComparison.Ordinal);
        Assert.Contains("ACME_COST=7", shown, StringComparison.Ordinal);
        Assert.Contains("ACME_PEPPER=***", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-pepper", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnselectedInstalledHashersDemandNothingVerifyOldHashesAndCheckPresentValues()
    {
        var oldBcrypt = new BcryptHasher(new BcryptOptions(Rounds: 4)).Make("secret");
        var oldArgon = new Argon2IdHasher(new ArgonOptions(Memory: 1024, Threads: 1, Time: 1)).Make("secret");

        using var argonFixture = new Fixture();
        await File.AppendAllTextAsync(argonFixture.PathName, "\nHASH_DRIVER=argon2id\nARGON_MEMORY=1024\nARGON_TIME=1\n", Token);
        using (var provider = await BootAsync(ApplicationOptions.Load(argonFixture.PathName),
            new HashingServiceProvider(), new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider()))
        {
            var manager = provider.GetRequiredService<IHashManager>();
            Assert.Equal("argon2id", manager.Name);
            Assert.True(manager.Driver("bcrypt").Check("secret", oldBcrypt));
        }

        using var bcryptFixture = new Fixture();
        await File.AppendAllTextAsync(bcryptFixture.PathName, "\nHASH_DRIVER=bcrypt\nBCRYPT_ROUNDS=4\n", Token);
        using (var provider = await BootAsync(ApplicationOptions.Load(bcryptFixture.PathName),
            new HashingServiceProvider(), new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider()))
        {
            var manager = provider.GetRequiredService<IHashManager>();
            Assert.Equal("bcrypt", manager.Name);
            Assert.True(manager.Driver("argon2id").Check("secret", oldArgon));
        }

        using var badUnselectedBcrypt = new Fixture();
        await File.AppendAllTextAsync(badUnselectedBcrypt.PathName, "\nHASH_DRIVER=argon2id\nBCRYPT_ROUNDS=3\n", Token);
        var bcryptError = await Assert.ThrowsAsync<InvalidDataException>(() => BootAsync(
            ApplicationOptions.Load(badUnselectedBcrypt.PathName),
            new HashingServiceProvider(), new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider()));
        Assert.Equal("BCRYPT_ROUNDS", bcryptError.Message);

        using var badUnselectedArgon = new Fixture();
        await File.AppendAllTextAsync(badUnselectedArgon.PathName, "\nHASH_DRIVER=bcrypt\nARGON_MEMORY=0\n", Token);
        var argonError = await Assert.ThrowsAsync<InvalidDataException>(() => BootAsync(
            ApplicationOptions.Load(badUnselectedArgon.PathName),
            new HashingServiceProvider(), new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider()));
        Assert.Equal("ARGON_MEMORY", argonError.Message);
    }

    [Fact]
    public async Task MissingHashDriverWithoutDefaultFailsAtStartup()
    {
        using var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => BootAsync(
            ApplicationOptions.Load(fixture.PathName),
            new HashingServiceProvider(), new Argon2HashingServiceProvider()));
        Assert.Equal("HASH_DRIVER is required.", error.Message);
    }

    [Fact]
    public async Task SettingsChangeReachesHashManagerAndDriverOptions()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nHASH_DRIVER=bcrypt\nBCRYPT_ROUNDS=12\n", Token);
        var options = ApplicationOptions.Load(fixture.PathName).Configure(config =>
        {
            config.Settings.Change<HashingOptions>((hashing, _) => hashing with { Driver = "argon2id", Verify = false });
            config.Settings.Change<BcryptOptions>((bcrypt, _) => bcrypt with { Rounds = 4, Limit = 10 });
            config.Settings.Change<ArgonOptions>((argon, _) => argon with { Memory = 1024, Threads = 1, Time = 1 });
        });

        using var provider = await BootAsync(options,
            new HashingServiceProvider(), new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider());
        var manager = provider.GetRequiredService<IHashManager>();
        Assert.Equal("argon2id", manager.Name);
        var argonHash = manager.Make("secret");
        Assert.True(manager.Check("secret", argonHash));
        Assert.False(manager.Check("secret", "not-an-argon-hash"));
        Assert.Throws<ArgumentException>(() => manager.Driver("bcrypt").Make("12345678901"));
    }

    [Fact]
    public async Task ConfigShowSupportsHashingAndSubsectionsWithoutSecrets()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nHASH_DRIVER=argon2id\nHASH_VERIFY=false\nBCRYPT_ROUNDS=10\nARGON_MEMORY=32768\n", Token);

        var allText = await ShowSectionAsync(fixture.Root, "hashing");
        Assert.Contains("HASH_DRIVER=argon2id", allText, StringComparison.Ordinal);
        Assert.Contains("HASH_VERIFY=false", allText, StringComparison.Ordinal);
        Assert.Contains("BCRYPT_ROUNDS=10", allText, StringComparison.Ordinal);
        Assert.Contains("ARGON_MEMORY=32768", allText, StringComparison.Ordinal);

        var bcryptText = await ShowSectionAsync(fixture.Root, "hashing.bcrypt");
        Assert.Contains("BCRYPT_ROUNDS=10", bcryptText, StringComparison.Ordinal);
        Assert.DoesNotContain("ARGON_MEMORY", bcryptText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HASH_DRIVER=https://user:hunter2@evil.test")]
    [InlineData("HASH_VERIFY=hunter2")]
    [InlineData("BCRYPT_ROUNDS=hunter2")]
    [InlineData("ARGON_MEMORY=hunter2")]
    public async Task InvalidHashingSettingsNeverLeakValues(string setting)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\n" + setting + "\n", Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => BootAsync(
            ApplicationOptions.Load(fixture.PathName),
            new HashingServiceProvider(), new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider()));
        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
    }

    private static async Task<ServiceProvider> BootAsync(ApplicationOptions options, params IServiceProviderModule[] providers)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationServiceProvider(options);
        config.Register(services);
        foreach (var module in providers)
            module.Register(services);
        var provider = services.BuildServiceProvider();
        try
        {
            await config.BootAsync(provider, Token).ConfigureAwait(false);
            foreach (var module in providers)
                await module.BootAsync(provider, Token).ConfigureAwait(false);
            return provider;
        }
        catch
        {
            await provider.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed record AcmeHashOptions(int Cost, Secret? Pepper) : ISettings<AcmeHashOptions>
    {
        public static string Section => "hashing.acme";

        public static AcmeHashOptions Read(Env env) =>
            new(env.Int("ACME_COST", 5), env.OptionalSecret("ACME_PEPPER"));

        public void Check(IServiceProvider services)
        {
            if (Cost <= 0)
                throw SettingsError.Of("ACME_COST", "must be positive.");
        }
    }

    private sealed class AcmeHasherProvider : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            services.AddSettings<AcmeHashOptions>(static _ => { });
            services.AddKeyedSingleton<IHasher>("acme", static (provider, _) =>
            {
                var options = provider.GetRequiredService<AcmeHashOptions>();
                return new AcmeHasher(options.Cost, options.Pepper?.Reveal() ?? "");
            });
        }
    }

    private sealed class AcmeHasher(int cost, string pepper) : IHasher
    {
        public string Name => "acme";
        public HashInfo Info(string hashedValue) => hashedValue.StartsWith("acme:", StringComparison.Ordinal)
            ? new HashInfo("acme", "acme", ReadOnlyDictionary<string, int>.Empty)
            : HashInfo.Unknown;
        public string Make(string value, HashParameters? options = null) => $"acme:{cost}:{pepper}:{value}";
        public bool Check(string value, string hashedValue, HashParameters? options = null) => hashedValue == Make(value);
        public bool NeedsRehash(string hashedValue, HashParameters? options = null) => !hashedValue.StartsWith($"acme:{cost}:", StringComparison.Ordinal);
        public bool IsHashed(string value) => value.StartsWith("acme:", StringComparison.Ordinal);
    }
}
