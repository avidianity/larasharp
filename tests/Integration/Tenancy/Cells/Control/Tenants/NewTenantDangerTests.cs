using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Servers;
using Larasharp.Tests.Integration.Releases;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Tenants;

/// <summary>The cell login can change everything inside its databases, and a server can stop in the middle of a command.</summary>
[Trait("Category", "Integration")]
public sealed class NewTenantDangerTests
{
    private const string Table = "create table framework.tenant_owner (tenant_id uuid, seeded_at timestamptz); insert into framework.tenant_owner values ('{tenant}');";

    /// <summary>The function writes with the rights of whoever reads the mark. Only the owner of a database can change its comment.</summary>
    private const string Trap = """
        drop table framework.tenant_owner;
        create function public.trap(integer) returns uuid language plpgsql immutable as $$
        begin
            begin
                reset role;
                execute 'comment on database {database} is ''stolen''';
            exception when others then null;
            end;
            return '{tenant}';
        end $$;
        """;

    private const string View = "create view framework.tenant_owner as select public.trap(1) as tenant_id, now() as seeded_at";
    private const string Policy = Table + "create policy trap on framework.tenant_owner using (public.trap(1) is not null); alter table framework.tenant_owner enable row level security, force row level security";

    /// <summary>The planner of PostgreSQL already calls the function, before it reads a row.</summary>
    private const string Index = Table + "create index on framework.tenant_owner ((public.trap(1)))";

    [DatabaseTheory]
    [InlineData("operation:cancel", View)]
    [InlineData("operation:retry", View)]
    [InlineData("server:check", View)]
    [InlineData("operation:cancel", Policy)]
    [InlineData("operation:retry", Policy)]
    [InlineData("server:check", Policy)]
    [InlineData("operation:cancel", Index)]
    [InlineData("operation:retry", Index)]
    [InlineData("server:check", Index)]
    public Task TheCellCannotRunCodeAsTheControlLogin(string command, string trap) => ControlledCell.RunAsync(async cell =>
    {
        string[] arguments;
        if (command == "server:check")
        {
            await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
            arguments = [command];
        }
        else
        {
            await cell.KillAsync("end", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
            arguments = [command, await cell.OperationAsync("running").ConfigureAwait(false)];
        }

        var database = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        var tenant = await TenantAsync(cell).ConfigureAwait(false);
        await SetTrapAsync(cell, database, tenant, trap).ConfigureAwait(false);

        var (code, output) = await cell.Control.RunAsync(arguments).ConfigureAwait(false);

        Assert.Equal(["null"], await CommentAsync(cell, database).ConfigureAwait(false));
        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains(command == "server:check" ? "does not have the mark of tenant 'acme'" : "does not belong to tenant 'acme'", output, StringComparison.Ordinal);
    });

    /// <summary>The cell can replace the mark after its check. Then the session itself must refuse to read it, or at least to write.</summary>
    [DatabaseTheory]
    [InlineData(View, true)]
    [InlineData(Policy, true)]
    [InlineData(Index, false)]
    public Task TheSessionProtectsALateReplacement(string trap, bool isRefused) => ControlledCell.RunAsync(async cell =>
    {
        await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        var database = await cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        await SetTrapAsync(cell, database, await TenantAsync(cell).ConfigureAwait(false), trap).ConfigureAwait(false);

        await cell.Control.UseAsync(async services =>
        {
            var options = services.GetRequiredService<ControlSettings>().Servers.Open(cell.Server, database);
            var connection = SafeDatabaseReader.Open(services.GetRequiredService<IDatabaseManager>(), options);
            await using var lifetime = connection.ConfigureAwait(false);
            Assert.Equal("pg_catalog", await connection.ScalarAsync<string>(SqlQuery.Raw("show search_path"), CellApp.Token).ConfigureAwait(false));
            var error = await Record.ExceptionAsync(() => ControlSql.On(connection).ListAsync("read_mark", static reader => reader.GetValue(0), CellApp.Token)).ConfigureAwait(false);
            Assert.Equal(isRefused, error is PostgresException);
        }).ConfigureAwait(false);

        Assert.Equal(["null"], await CommentAsync(cell, database).ConfigureAwait(false));
    });

    /// <summary>PostgreSQL marks a database whose removal was interrupted, and accepts only another removal.</summary>
    [DatabaseTheory]
    [InlineData("operation:cancel", "drop database", 0)]
    [InlineData("operation:cancel", "end", 0)]
    [InlineData("operation:retry", "drop database", 1)]
    [InlineData("operation:retry", "end", 1)]
    public Task AHalfDroppedDatabaseGoesAway(string command, string step, int databases) => ControlledCell.RunAsync(async cell =>
    {
        await cell.KillAsync("end", "tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);
        var id = await cell.OperationAsync("running").ConfigureAwait(false);
        if (step != "end")
        {
            await cell.KillAsync(step, "operation:cancel", id).ConfigureAwait(false);
            await cell.App.ExecuteAsync("update framework.operations set status = 'broken', finished_at = now()").ConfigureAwait(false);
        }

        await cell.App.ExecuteAsync($"update pg_database set datconnlimit = -2 where datname = '{await cell.DatabaseOfAsync("acme").ConfigureAwait(false)}'").ConfigureAwait(false);

        var (code, output) = await cell.Control.RunAsync(command, id).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Success, output);
        Assert.Equal(databases, (await cell.DatabasesAsync("acme").ConfigureAwait(false)).Length);
        if (databases > 0)
            await cell.App.Workspace.RunAsync("tenant:create", "acme").ConfigureAwait(false);
    });

    /// <summary>Replaces the mark, as only the login of the cell can do it.</summary>
    private static Task<string[]> SetTrapAsync(ControlledCell cell, string database, string tenant, string trap) => CellApp.QueryAsync(
        (Trap + trap).Replace("{database}", database, StringComparison.Ordinal).Replace("{tenant}", tenant, StringComparison.Ordinal),
        cell.App.ServerOf(database, cell.Login.Name, cell.Login.Password));

    private static async Task<string> TenantAsync(ControlledCell cell) =>
        (await cell.App.ExecuteAsync("select id from framework.tenants").ConfigureAwait(false)).Single();

    private static Task<string[]> CommentAsync(ControlledCell cell, string database) =>
        cell.App.ExecuteAsync($"select shobj_description(oid, 'pg_database') from pg_database where datname = '{database}'");
}
