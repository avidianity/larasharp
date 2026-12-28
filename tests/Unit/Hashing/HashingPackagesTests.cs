using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Xunit;

namespace Larasharp.Tests.Unit.Hashing;

public sealed class HashingPackagesTests
{
    private static readonly BcryptOptions FastBcrypt = new(Rounds: 4);
    private static readonly ArgonOptions FastArgon = new(Memory: 1024, Threads: 1, Time: 1);

    [Theory]
    [InlineData("bcrypt", "HASH_DRIVER=bcrypt needs package Larasharp.Hashing.Bcrypt.")]
    [InlineData("argon", "HASH_DRIVER=argon needs package Larasharp.Hashing.Argon2.")]
    [InlineData("argon2i", "HASH_DRIVER=argon2i needs package Larasharp.Hashing.Argon2.")]
    [InlineData("argon2id", "HASH_DRIVER=argon2id needs package Larasharp.Hashing.Argon2.")]
    [InlineData("custom", "HASH_DRIVER names a driver that no installed package registers.")]
    public async Task ADefaultDriverWithoutItsPackageFailsAtStartup(string driver, string expected)
    {
        await using var services = Build(driver);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new HashingServiceProvider().BootAsync(services, TestContext.Current.CancellationToken));
        Assert.Equal(expected, error.Message);
        Assert.True(error.Data["larasharp.config.safe"] is true);
    }

    [Theory]
    [InlineData("argon")]
    [InlineData("argon2i")]
    [InlineData("argon2id")]
    public async Task TheArgon2PackageWorksWithoutTheBcryptPackage(string driver)
    {
        await using var services = Build(driver, new Argon2HashingServiceProvider());
        await new HashingServiceProvider().BootAsync(services, TestContext.Current.CancellationToken);
        var manager = services.GetRequiredService<IHashManager>();

        var hash = manager.Make("secret");
        Assert.True(manager.Check("secret", hash));
        Assert.True(manager.VerifyConfiguration(hash));
        Assert.Same(manager.Driver("argon"), manager.Driver("argon2i"));
        var error = Assert.Throws<InvalidOperationException>(() => manager.Driver("bcrypt"));
        Assert.StartsWith("No installed package registers the hash driver 'bcrypt'.", error.Message, StringComparison.Ordinal);
        Assert.Contains("new BcryptHashingServiceProvider().Register(services)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHashOfTheOtherPackageNeedsARehashAfterTheDefaultChanges()
    {
        var old = new BcryptHasher(FastBcrypt).Make("secret");
        await using var services = Build("argon2id", new BcryptHashingServiceProvider(), new Argon2HashingServiceProvider());
        var manager = services.GetRequiredService<IHashManager>();

        Assert.True(manager.IsHashed(old));
        Assert.Equal("bcrypt", manager.Info(old).AlgorithmName);
        Assert.True(manager.Driver("bcrypt").Check("secret", old));
        Assert.True(manager.NeedsRehash(old));
        Assert.False(manager.VerifyConfiguration(old));
        Assert.False(manager.NeedsRehash(manager.Make("secret")));
    }

    [Fact]
    public async Task AHashWhosePackageIsMissingNeverPasses()
    {
        var stored = new Argon2IdHasher(FastArgon).Make("secret");
        await using var services = Build("bcrypt", new BcryptHashingServiceProvider());
        var manager = services.GetRequiredService<IHashManager>();

        var error = Assert.Throws<InvalidOperationException>(() => manager.Check("secret", stored));
        Assert.Equal("This password does not use the Bcrypt algorithm.", error.Message);
        Assert.False(manager.Check("secret", stored, new HashParameters { Verify = false }));
        Assert.True(manager.NeedsRehash(stored));
        Assert.False(manager.IsHashed(stored));
        Assert.Same(HashInfo.Unknown, manager.Info(stored));
        Assert.False(manager.VerifyConfiguration(stored));
    }

    private static ServiceProvider Build(string driver, params IServiceProviderModule[] packages)
    {
        var services = new ServiceCollection()
            .AddSingleton(new HashingOptions(driver))
            .AddSingleton(FastBcrypt)
            .AddSingleton(FastArgon);
        new HashingServiceProvider().Register(services);
        foreach (var package in packages)
            package.Register(services);
        return services.BuildServiceProvider();
    }
}
