using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Uses a tenant database with a login that owns its objects, but not the database itself.</summary>
[Trait("Category", "Integration")]
public sealed class CellTenantRightsTests
{
    /// <summary>These are all rights that a cell needs on a tenant database besides the objects that it owns. The guide lists the same.</summary>
    private const string Grants = """
        revoke all on database "{1}" from public;
        grant connect on database "{1}" to {0};
        grant usage, create on schema public to {0}
        """;

    /// <summary>The source still has to get the table of the revoked tokens, so the migration of this package runs with the restricted login.</summary>
    [DatabaseFact]
    public Task MovedDatabaseNeedsNoRightToCreateSchemas() => CellApp.RunInCellAsync(async app =>
    {
        app.Set("APP_INSTANCE", "cell-b");
        await app.Workspace.RunAsync("tenant:migrate:rollback", "--tenant=bb", "--step=1").ConfigureAwait(false);
        app.Set("APP_INSTANCE", "cell-a");
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        var (copy, move) = await CopyAsync(app, login).ConfigureAwait(false);
        await login.OwnAsync(copy).ConfigureAwait(false);

        await app.Workspace.RunAsync("cell:prepare", move).ConfigureAwait(false);
        await app.ExecuteAsync($"update framework.tenants set database_name = '{copy}' where code = 'bb'").ConfigureAwait(false);
        await app.AssignAsync("bb", "cell-a").ConfigureAwait(false);

        await app.Workspace.RunAsync("tenant:migrate", "--tenant=bb").ConfigureAwait(false);
        await app.UseCellAsync("cell-a", (services, _) => TenancyWorkspace.InTenantAsync(services, "bb", async tenant =>
        {
            var store = tenant.GetRequiredService<ITokenRevocationStore>();
            Assert.False(await store.IsRevokedAsync("token", CellApp.Token).ConfigureAwait(false));
            await store.RevokeAsync("token", TimeSpan.FromHours(1), CellApp.Token).ConfigureAwait(false);
            Assert.True(await store.IsRevokedAsync("token", CellApp.Token).ConfigureAwait(false));
        })).ConfigureAwait(false);
    });

    /// <summary>A later migration can replace a function or change a type only with the login that owns it.</summary>
    [DatabaseTheory]
    [InlineData("create function price(amount integer) returns integer language sql return amount", "routine public.price(amount integer)")]
    [InlineData("create aggregate total(integer) (sfunc = int4pl, stype = integer)", "routine public.total(integer)")]
    [InlineData("create aggregate rows(*) (sfunc = int8inc, stype = bigint, initcond = 0)", "routine public.rows()")]
    [InlineData(
        "create aggregate pct(double precision order by anyelement) (sfunc = ordered_set_transition, stype = internal, finalfunc = percentile_disc_final, finalfunc_extra)",
        "routine public.pct(double precision, anyelement)")]
    [InlineData(
        "create aggregate place(variadic \"any\" order by variadic \"any\") (sfunc = ordered_set_transition_multi, stype = internal, finalfunc = rank_final, finalfunc_extra, hypothetical)",
        "routine public.place(\"any\")")]
    [InlineData("create procedure book(amount integer, out id integer) language sql as 'select amount'", "routine public.book(IN amount integer, OUT id integer)")]
    [InlineData("create type color as enum ('red')", "type public.color")]
    [InlineData("create type size as (width integer)", "type public.size")]
    [InlineData("create domain code as text", "type public.code")]
    [InlineData("create type span as range (subtype = integer)", "type public.span")]
    [InlineData("create view things as select 1 as id", "table public.things")]
    [InlineData("create table numbered (id serial, code integer generated always as identity)", "table public.numbered")]
    public Task PreparationSaysHowToGetEachObjectOfAnotherLogin(string sql, string name) => CellApp.RunInCellAsync(async app =>
    {
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        var (copy, move) = await CopyAsync(app, login).ConfigureAwait(false);
        await login.OwnAsync(copy).ConfigureAwait(false);
        // An object of an extension belongs to whoever installed the extension, and no migration changes it.
        await CellApp.QueryAsync("create extension citext", app.ServerOf(copy)).ConfigureAwait(false);
        await CellApp.QueryAsync(sql, app.ServerOf(copy)).ConfigureAwait(false);

        var (exitCode, output) = await app.Workspace.TryRunAsync("cell:prepare", move).ConfigureAwait(false);

        Assert.NotEqual(0, exitCode);
        const string Start = "and then run 'cell:prepare' again:\n";
        Assert.Contains($"Database '{copy}' has objects of another login. ", output, StringComparison.Ordinal);
        var statements = output[(output.IndexOf(Start, StringComparison.Ordinal) + Start.Length)..].Trim();
        Assert.Equal($"alter {name} owner to {login.Name};", statements);

        await CellApp.QueryAsync(statements, app.ServerOf(copy)).ConfigureAwait(false);
        await app.Workspace.RunAsync("cell:prepare", move).ConfigureAwait(false);
    });

    /// <summary>Copies the database of <c>bb</c> for a move to this cell, and lets the login use it.</summary>
    private static async Task<(string Database, string Move)> CopyAsync(CellApp app, CellLogin login)
    {
        var copy = app.Workspace.DatabaseName("bb-copy");
        await app.ExecuteAsync($"create database \"{copy}\" template \"{app.Workspace.DatabaseName("bb")}\"").ConfigureAwait(false);
        await CellApp.QueryAsync(
            Grants.Replace("{0}", login.Name, StringComparison.Ordinal).Replace("{1}", copy, StringComparison.Ordinal), app.ServerOf(copy)).ConfigureAwait(false);
        app.Set("TENANCY_DB_USERNAME", login.Name);
        app.Set("TENANCY_DB_PASSWORD", login.Password);
        return (copy, (await app.HoldAsync("bb", "cell-a", "copying", copy).ConfigureAwait(false)).ToString());
    }
}
