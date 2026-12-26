using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Tokens;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

[Trait("Category", "Integration")]
public sealed class TenantOAuthTests
{
    /// <summary>Installs OAuth as a developer does, and creates a client in one tenant.</summary>
    [DatabaseTheory, EveryDatabase]
    public Task EachTenantHasItsOwnAuthorizationServerTables(string driver) => TenancyDrivers.RunInstalledAsync(
        driver,
        async workspace =>
        {
            await workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
            Assert.Contains($"database/tenant/migrations/{driver}/", await workspace.RunAsync("oauth:install").ConfigureAwait(false), StringComparison.Ordinal);
            await workspace.RunAsync("tenant:migrate").ConfigureAwait(false);
            await workspace.CreateTenantsAsync("bb").ConfigureAwait(false);

            await workspace.RunAsync("tenant:run", "aa", "--", "oauth:client", "Portal", "--public", "--redirect=https://a.example/cb").ConfigureAwait(false);

            Assert.Contains("Portal", await workspace.RunAsync("tenant:run", "aa", "--", "oauth:clients").ConfigureAwait(false), StringComparison.Ordinal);
            Assert.DoesNotContain("Portal", await workspace.RunAsync("tenant:run", "bb", "--", "oauth:clients").ConfigureAwait(false), StringComparison.Ordinal);
            Assert.NotEqual(0, (await workspace.TryRunAsync("oauth:clients").ConfigureAwait(false)).ExitCode);
        },
        "OAUTH_CONSENT_URL=https://app.example.com/consent\nOAUTH_PRIVATE_KEY=" + SigningKeys.Generate(),
        new OAuthServiceProvider());
}
