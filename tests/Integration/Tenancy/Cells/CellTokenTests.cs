using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Revokes tokens in cells. Every cell signs with the same key, so a token stays valid after a move.</summary>
[Trait("Category", "Integration")]
public sealed class CellTokenTests
{
    private const string Host = "aa.example.com";
    private const string CentralHost = "admin.example.com";
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [DatabaseFact]
    public Task RevokedTokenStaysRevokedAfterAMove() => CellApp.RunInCellAsync(async app =>
    {
        string revoked, used, valid;
        var first = await StartAsync(app).ConfigureAwait(false);
        await using (first.ConfigureAwait(false))
        {
            revoked = await AskAsync(first, Host, "access").ConfigureAwait(false);
            used = await AskAsync(first, Host, "refresh").ConfigureAwait(false);
            valid = await AskAsync(first, Host, "access").ConfigureAwait(false);
            Assert.Equal("done", await AskAsync(first, Host, "revoke/token", revoked).ConfigureAwait(false));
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
            await AskAsync(web, Host, "access/check", revoked).ConfigureAwait(false),
            await AskAsync(web, Host, "refresh/check", used).ConfigureAwait(false),
            await AskAsync(web, Host, "access/check", valid).ConfigureAwait(false),
        ];
    });

    /// <summary>The cache of the installation before the cells knows what was revoked, and no cell reads it. So a cell refuses every older token.</summary>
    [DatabaseTheory]
    [InlineData(Host)]
    [InlineData(CentralHost)]
    public Task TokenFromBeforeTheCellsNeverWorksAgain(string host) => CellApp.RunAsync(async app =>
    {
        await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
        var old = await StartAsync(app).ConfigureAwait(false);
        string revoked, valid, refresh;
        await using (old.ConfigureAwait(false))
        {
            revoked = await AskAsync(old, host, "access").ConfigureAwait(false);
            valid = await AskAsync(old, host, "access").ConfigureAwait(false);
            refresh = await AskAsync(old, host, "refresh").ConfigureAwait(false);
            await AskAsync(old, host, "revoke/token", revoked).ConfigureAwait(false);
            Assert.Equal("false", await AskAsync(old, host, "access/check", revoked).ConfigureAwait(false));
            Assert.Equal("true", await AskAsync(old, host, "access/check", valid).ConfigureAwait(false));
        }

        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        await app.AssignAsync("aa", "cell-a").ConfigureAwait(false);
        app.Set("APP_INSTANCE", "cell-a");
        var cell = await StartAsync(app).ConfigureAwait(false);
        await using var lifetime = cell.ConfigureAwait(false);

        Assert.Equal("false", await AskAsync(cell, host, "access/check", revoked).ConfigureAwait(false));
        Assert.Equal("false", await AskAsync(cell, host, "access/check", valid).ConfigureAwait(false));
        Assert.Equal("false", await AskAsync(cell, host, "refresh/check", refresh).ConfigureAwait(false));
        Assert.Equal("true", await AskAsync(cell, host, "access/check", await AskAsync(cell, host, "access").ConfigureAwait(false)).ConfigureAwait(false));
    });

    /// <summary>Every cell serves the central hosts, so a token that one of them revokes must not work in another one.</summary>
    [DatabaseFact]
    public Task TokenOfACentralHostIsRevokedInEveryCell() => CellApp.RunInCellAsync(async app =>
    {
        string revoked, used;
        var first = await StartAsync(app).ConfigureAwait(false);
        await using (first.ConfigureAwait(false))
        {
            revoked = await AskAsync(first, CentralHost, "access").ConfigureAwait(false);
            used = await AskAsync(first, CentralHost, "refresh").ConfigureAwait(false);
            Assert.Equal("true", await AskAsync(first, CentralHost, "access/check", revoked).ConfigureAwait(false));
            await AskAsync(first, CentralHost, "revoke/token", revoked).ConfigureAwait(false);
            Assert.Equal("false", await AskAsync(first, CentralHost, "access/check", revoked).ConfigureAwait(false));
            Assert.Equal("true", await AskAsync(first, CentralHost, "refresh/check", used).ConfigureAwait(false));
            Assert.Equal("false", await AskAsync(first, CentralHost, "refresh/check", used).ConfigureAwait(false));
        }

        app.Set("APP_INSTANCE", "cell-b");
        var second = await StartAsync(app).ConfigureAwait(false);
        await using var lifetime = second.ConfigureAwait(false);
        Assert.Equal("false", await AskAsync(second, CentralHost, "access/check", revoked).ConfigureAwait(false));
        Assert.Equal("false", await AskAsync(second, CentralHost, "refresh/check", used).ConfigureAwait(false));
    });

    /// <summary>The guide shows this way for a service that signs tokens for the application with the same key.</summary>
    [DatabaseFact]
    public Task CellAcceptsTheTokenOfAnotherServiceThatNamesThePlace() => CellApp.RunInCellAsync(async app =>
    {
        var web = await StartAsync(app).ConfigureAwait(false);
        await using var lifetime = web.ConfigureAwait(false);
        var options = web.Web.Services.GetRequiredService<JwtOptions>();
        var claims = new Dictionary<string, object?> { ["sub"] = "7" };
        var tenant = new TenantScope((await TenantGateModule.FindAsync(web.Web.Services, "aa").ConfigureAwait(false)).Id.ToString("D"));

        foreach (var (host, scope) in ((string, TenantScope?)[])[(CentralHost, null), (Host, tenant)])
        {
            var token = new JwtTokenService(options, isolation: scope) { RevocationPlace = "database" }.CreateToken(claims);
            Assert.Equal("true", await AskAsync(web, host, "access/check", token).ConfigureAwait(false));
            await AskAsync(web, host, "revoke/token", token).ConfigureAwait(false);
            Assert.Equal("false", await AskAsync(web, host, "access/check", token).ConfigureAwait(false));

            var withoutPlace = new JwtTokenService(options, isolation: scope).CreateToken(claims);
            Assert.Equal("false", await AskAsync(web, host, "access/check", withoutPlace).ConfigureAwait(false));
        }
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
    public Task RevocationEndsWithTheTokenAndIsRemovedADayLater() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (services, clock) =>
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
        }).ConfigureAwait(false);

        // Another machine may be behind this clock, so it still needs the row for some time.
        clock.Advance(TimeSpan.FromMinutes(6));
        await RevokeNextAsync().ConfigureAwait(false);
        await AssertRowsAsync("forever", "long", "next", "short").ConfigureAwait(false);
        clock.Advance(TimeSpan.FromHours(23));
        await RevokeNextAsync().ConfigureAwait(false);
        await AssertRowsAsync("forever", "long", "next", "short").ConfigureAwait(false);
        clock.Advance(Hour);
        await RevokeNextAsync().ConfigureAwait(false);
        await AssertRowsAsync("forever", "long", "next").ConfigureAwait(false);

        async Task RevokeNextAsync()
        {
            await CellApp.BeatAsync(services).ConfigureAwait(false);
            await InStoreAsync(services, store => store.RevokeAsync("next", Hour, CellApp.Token)).ConfigureAwait(false);
        }

        async Task AssertRowsAsync(params string[] tokens) => Assert.Equal(
            tokens,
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

        await app.ExecuteAsync("drop table framework.revoked_tokens").ConfigureAwait(false);
        var scope = services.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var store = scope.ServiceProvider.GetRequiredService<ITokenRevocationStore>();
        Assert.Equal(
            "The central database has no table for revoked tokens. Run 'cell:install' and then 'migrate'.",
            (await Assert.ThrowsAsync<TenancyException>(() => store.IsRevokedAsync("token", CellApp.Token)).ConfigureAwait(false)).Message);
    }));

    private sealed record TenantScope(string? Current) : IIsolationScope
    {
        public Func<Func<Task>, Task> Capture() => static work => work();
    }

    private static Task<TenancyWebApp> StartAsync(CellApp app) =>
        TenancyWebApp.StartAsync(app.Workspace, controllers: [typeof(TenantCredentialsController), typeof(CentralCredentialsController)]);

    /// <summary>Issues, checks, or revokes a token on a host.</summary>
    private static Task<string> AskAsync(TenancyWebApp web, string host, string action, string token = "") =>
        web.GetAsync(host, TenantCredentialsController.PathFor(host) + action, (TenantCredentialsController.ValueHeader, token));

    private static async Task<bool> TryRevokeAsync(IServiceProvider services, string token)
    {
        var isRevoked = false;
        await InStoreAsync(services, async store => isRevoked = await store.TryRevokeAsync(token, Hour, CellApp.Token).ConfigureAwait(false)).ConfigureAwait(false);
        return isRevoked;
    }

    private static Task InStoreAsync(IServiceProvider services, Func<ITokenRevocationStore, Task> action) =>
        TenancyWorkspace.InTenantAsync(services, "aa", tenant => action(tenant.GetRequiredService<ITokenRevocationStore>()));
}
