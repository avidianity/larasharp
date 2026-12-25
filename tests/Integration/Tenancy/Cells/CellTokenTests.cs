using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Revokes tokens in cells. Every cell signs with the same key, so a token stays valid after a move.</summary>
[Trait("Category", "Integration")]
public sealed class CellTokenTests
{
    private const string Host = "aa.example.com";
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [DatabaseFact]
    public Task RevokedTokenStaysRevokedAfterAMove() => CellApp.RunInCellAsync(async app =>
    {
        string revoked, used, valid;
        var first = await StartAsync(app).ConfigureAwait(false);
        await using (first.ConfigureAwait(false))
        {
            revoked = await first.GetAsync(Host, "/credentials/access").ConfigureAwait(false);
            used = await first.GetAsync(Host, "/credentials/refresh").ConfigureAwait(false);
            valid = await first.GetAsync(Host, "/credentials/access").ConfigureAwait(false);
            Assert.Equal("done", await first.GetAsync(Host, "/credentials/revoke/token", (TenantCredentialsController.ValueHeader, revoked)).ConfigureAwait(false));
            Assert.Equal(["false", "true", "true"], await CheckAsync(first).ConfigureAwait(false));
        }

        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        app.Set("APP_INSTANCE", "cell-b");
        var second = await StartAsync(app).ConfigureAwait(false);
        await using (second.ConfigureAwait(false))
            Assert.Equal(["false", "false", "true"], await CheckAsync(second).ConfigureAwait(false));

        // A refresh token works once, so the first check uses it.
        async Task<string[]> CheckAsync(TenancyWebApp web) =>
        [
            await web.GetAsync(Host, "/credentials/access/check", (TenantCredentialsController.ValueHeader, revoked)).ConfigureAwait(false),
            await web.GetAsync(Host, "/credentials/refresh/check", (TenantCredentialsController.ValueHeader, used)).ConfigureAwait(false),
            await web.GetAsync(Host, "/credentials/access/check", (TenantCredentialsController.ValueHeader, valid)).ConfigureAwait(false),
        ];
    });

    [DatabaseFact]
    public Task TokenOfACentralHostIsRevokedInTheCache() => CellApp.RunInCellAsync(async app =>
    {
        const string Central = "admin.example.com";
        var web = await StartAsync(app).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);
        var token = await web.GetAsync(Central, "/central-credentials/access").ConfigureAwait(false);
        Assert.Equal("true", await web.GetAsync(Central, "/central-credentials/access/check", (TenantCredentialsController.ValueHeader, token)).ConfigureAwait(false));

        await web.GetAsync(Central, "/central-credentials/revoke/token", (TenantCredentialsController.ValueHeader, token)).ConfigureAwait(false);

        Assert.Equal("false", await web.GetAsync(Central, "/central-credentials/access/check", (TenantCredentialsController.ValueHeader, token)).ConfigureAwait(false));
        var refresh = await web.GetAsync(Central, "/central-credentials/refresh").ConfigureAwait(false);
        Assert.Equal("true", await web.GetAsync(Central, "/central-credentials/refresh/check", (TenantCredentialsController.ValueHeader, refresh)).ConfigureAwait(false));
        Assert.Equal("false", await web.GetAsync(Central, "/central-credentials/refresh/check", (TenantCredentialsController.ValueHeader, refresh)).ConfigureAwait(false));
    });

    /// <summary>Two requests with the same refresh token must not both get new tokens.</summary>
    [DatabaseFact]
    public Task OnlyOneOfManyCallersRevokesAToken() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
    {
        for (var round = 0; round < 5; round++)
        {
            var winners = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => TryRevokeAsync(services, "token"))).ConfigureAwait(false);
            Assert.Single(winners, static won => won);
            clock.Advance(Hour);
            await CellApp.BeatAsync(services).ConfigureAwait(false);
        }
    }));

    [DatabaseFact]
    public Task RevocationEndsWithTheTokenAndIsRemoved() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
    {
        await InStoreAsync(services, async store =>
        {
            await store.RevokeAsync("short", Hour, CellApp.Token).ConfigureAwait(false);
            await store.RevokeAsync("long", 2 * Hour, CellApp.Token).ConfigureAwait(false);
            await store.RevokeAsync("long", Hour, CellApp.Token).ConfigureAwait(false);
            await store.RevokeAsync("forever", TimeSpan.MaxValue, CellApp.Token).ConfigureAwait(false);
            await store.RevokeAsync("over", TimeSpan.Zero, CellApp.Token).ConfigureAwait(false);
            Assert.False(await store.TryRevokeAsync("over", TimeSpan.Zero, CellApp.Token).ConfigureAwait(false));
            Assert.Equal("short long forever", await KnownAsync(store).ConfigureAwait(false));
        }).ConfigureAwait(false);

        clock.Advance(Hour);
        await CellApp.BeatAsync(services).ConfigureAwait(false);

        await InStoreAsync(services, async store =>
        {
            Assert.Equal("long forever", await KnownAsync(store).ConfigureAwait(false));
            await store.RevokeAsync("next", Hour, CellApp.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        Assert.Equal(
            ["forever", "long", "next"],
            await CellApp.QueryAsync("select token_id from framework.revoked_tokens order by token_id", app.ServerOf(app.Workspace.DatabaseName("aa"))).ConfigureAwait(false));

        static async Task<string> KnownAsync(ITokenRevocationStore store)
        {
            List<string> known = [];
            foreach (var token in (string[])["short", "long", "forever", "over"])
            {
                if (await store.IsRevokedAsync(token, CellApp.Token).ConfigureAwait(false))
                    known.Add(token);
            }

            return string.Join(' ', known);
        }
    }));

    [DatabaseFact]
    public Task MissingTableSaysWhatToRun() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, _) =>
    {
        await CellApp.QueryAsync("drop table framework.revoked_tokens", app.ServerOf(app.Workspace.DatabaseName("aa"))).ConfigureAwait(false);

        await InStoreAsync(services, async store =>
        {
            foreach (var use in (Func<Task>[])[() => store.IsRevokedAsync("token", CellApp.Token), () => store.RevokeAsync("token", Hour, CellApp.Token)])
            {
                Assert.Equal(
                    "The database of tenant 'aa' has no table for revoked tokens. Run 'cell:install' and then 'tenant:migrate'.",
                    (await Assert.ThrowsAsync<TenancyException>(use).ConfigureAwait(false)).Message);
            }
        }).ConfigureAwait(false);
    }));

    private static Task<TenancyWebApp> StartAsync(CellApp app) =>
        TenancyWebApp.StartAsync(app.Workspace, controllers: [typeof(TenantCredentialsController), typeof(CentralCredentialsController)]);

    private static async Task<bool> TryRevokeAsync(IServiceProvider services, string token)
    {
        var isRevoked = false;
        await InStoreAsync(services, async store => isRevoked = await store.TryRevokeAsync(token, Hour, CellApp.Token).ConfigureAwait(false)).ConfigureAwait(false);
        return isRevoked;
    }

    private static Task InStoreAsync(IServiceProvider services, Func<ITokenRevocationStore, Task> action) =>
        TenancyWorkspace.InTenantAsync(services, "aa", tenant => action(tenant.GetRequiredService<ITokenRevocationStore>()));
}
