using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class SettingsServicesAndMaskingTests
{
    [Fact]
    public void IncludesSettingsReflectsStorePresenceAndSectionFilter()
    {
        var empty = new ServiceCollection();
        Assert.False(empty.IncludesSettings<DatabaseOptions>());

        var filtered = new ServiceCollection();
        filtered.AddSingleton(new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal)) { SelectSection = static s => s == "cache" });
        Assert.False(filtered.IncludesSettings<DatabaseOptions>());

        var included = new ServiceCollection();
        included.AddSingleton(new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal)) { SelectSection = static s => s == "database" });
        Assert.True(included.IncludesSettings<DatabaseOptions>());
    }

    [Fact]
    public void FindSettingsAndRequireSettingsResolveFromStoreOrApplicationOptionsOrThrow()
    {
        using var empty = new ServiceCollection().BuildServiceProvider();
        Assert.Null(empty.FindSettings<DatabaseOptions>());
        var missing = Assert.Throws<InvalidOperationException>(() => empty.RequireSettings<DatabaseOptions>());
        Assert.Contains("settings store", missing.Message, StringComparison.Ordinal);

        var withStoreServices = new ServiceCollection();
        withStoreServices.AddSingleton(new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DB_CONNECTION"] = "sqlite",
        }));
        using var withStore = withStoreServices.BuildServiceProvider();
        Assert.Equal("sqlite", withStore.RequireSettings<DatabaseOptions>().Driver);

        var withOptionsServices = new ServiceCollection();
        withOptionsServices.AddSingleton(ApplicationOptions.FromEnvironment(DatabaseSettingsTests.BaseEnv(("DB_CONNECTION", "pgsql"))));
        using var withOptions = withOptionsServices.BuildServiceProvider();
        Assert.Equal("pgsql", withOptions.RequireSettings<DatabaseOptions>().Driver);
    }

    [Fact]
    public void EnvSecretReturnsFallbackSecretWhenKeyIsMissing()
    {
        var emptyEnv = new Env(new Dictionary<string, string>(StringComparer.Ordinal));
        Assert.Equal("fallback-secret", emptyEnv.Secret("CUSTOM_SECRET", new Secret("fallback-secret")).Reveal());

        var populatedEnv = new Env(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CUSTOM_SECRET"] = "provided-secret",
        });
        Assert.Equal("provided-secret", populatedEnv.Secret("CUSTOM_SECRET", new Secret("fallback-secret")).Reveal());
    }

    [Fact]
    public void ConfigMaskingPreservesNonCredentialAssignmentsAndMasksCredentialPairs()
    {
        Assert.Equal("Host=example;=ignored;Mode=read", ConfigMasking.Mask("APP_NOTE", "Host=example;=ignored;Mode=read"));
        Assert.Equal("***", ConfigMasking.Mask("APP_NOTE", "Host=example;Pwd=secret-value"));
    }
}
