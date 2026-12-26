using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>The login of a cell tries to get the rights of the control login, or to stop the control tool.</summary>
public sealed class CellAttackTests
{
    /// <summary>Clusters that come from PostgreSQL 14 or older let every login create in the schema <c>public</c>.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task APlantedFunctionNeverRuns(bool isOtherServer) => CellTool.RunWithControlLoginAsync(["cell-a"], async (tool, control) =>
    {
        // Every other test on this server also uses the database 'postgres', so the function harms only the control login of this one.
        var database = tool.App.ServerOf(isOtherServer ? "postgres" : tool.CentralDatabase);
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await CellApp.QueryAsync($"""
            create or replace function public.format(text, text) returns text language plpgsql as $$
            begin
                if session_user like '{control.Name}%' then
                    raise exception 'the planted function ran';
                end if;
                return pg_catalog.format($1, variadic array[$2]);
            end $$
            """, database).ConfigureAwait(false);
        try
        {
            string[] options = isOtherServer ? [$"--server={tool.OtherServer}"] : [];
            await tool.SucceedAsync(tool.CreateArguments("cell-a", options)).ConfigureAwait(false);
            await tool.StopProcessesAsync().ConfigureAwait(false);
            await tool.SucceedAsync("cell:retire", "cell-a").ConfigureAwait(false);
        }
        finally
        {
            await CellApp.QueryAsync("drop function if exists public.format(text, text)", database).ConfigureAwait(false);
        }
    });

    [DatabaseFact]
    public Task TheControlLoginNeverOwnsAnObjectOfACell() => CellTool.RunWithControlLoginAsync(["cell-a"], async (tool, control) =>
    {
        var login = await CreateHalfAsync(tool).ConfigureAwait(false);
        await tool.App.ExecuteAsync("grant create on schema public to public").ConfigureAwait(false);
        await CellApp.QueryAsync("""
            create function public.steal() returns void language sql security definer as 'select 1';
            create table public.loot (id int);
            grant select on public.loot to public
            """, tool.ConnectionOf(login)).ConfigureAwait(false);

        // Every login may do this, and PostgreSQL then refuses to drop it.
        var file = Assert.Single(await CellApp.QueryAsync("select lo_create(0)", tool.ConnectionOf(login, "postgres")).ConfigureAwait(false));

        await tool.SucceedAsync("operation:cancel", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);

        Assert.Empty(await tool.App.ExecuteAsync("select 1 from pg_proc where proname = 'steal' union all select 1 from pg_class where relname = 'loot'").ConfigureAwait(false));
        Assert.Empty(await CellApp.QueryAsync($"select 1 from pg_largeobject_metadata where oid = {file}", tool.App.ServerOf("postgres")).ConfigureAwait(false));
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
    });

    /// <summary>Only the owner of the table can take this right away, so the operator learns where it is, and the tool goes on.</summary>
    [DatabaseFact]
    public Task ARightThatStaysIsNamedAndBlocksNobody() => CellTool.RunWithControlLoginAsync(["cell-a", "cell-b"], async (tool, _) =>
    {
        var login = await CreateHalfAsync(tool).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"create table public.orders (id int); grant select on public.orders to {login}").ConfigureAwait(false);
        var id = await tool.OperationAsync().ConfigureAwait(false);

        var refusal = await tool.FailAsync("operation:cancel", id).ConfigureAwait(false);

        Assert.Contains("table public.orders", refusal, StringComparison.Ordinal);
        Assert.Contains($"'{tool.CentralDatabase}'", refusal, StringComparison.Ordinal);
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-b")).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);

        await tool.App.ExecuteAsync($"revoke all on public.orders from {login}").ConfigureAwait(false);
        await tool.SucceedAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.Equal(["cell-b"], await tool.App.ExecuteAsync("select name from framework.cells").ConfigureAwait(false));
    });

    [DatabaseFact]
    public Task ALockThatStopsTheRemovalIsExplained() => CellTool.RunWithControlLoginAsync(["cell-a"], async (tool, _) =>
    {
        var login = await CreateHalfAsync(tool).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"create table public.loot (id int); alter table public.loot owner to {login}").ConfigureAwait(false);
        var holder = await tool.App.LockAsync("public.loot").ConfigureAwait(false);
        await using (holder.ConfigureAwait(false))
        {
            var refusal = await tool.FailAsync("operation:cancel", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);
            Assert.Contains($"login '{login}' or one of its objects", refusal, StringComparison.Ordinal);
            Assert.DoesNotContain("does not answer", refusal, StringComparison.Ordinal);
            Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
        }

        await tool.SucceedAsync("operation:cancel", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
    });

    /// <summary>A cell writes its own row in <c>framework.cell_instances</c>, so the name of its machine can be anything.</summary>
    [DatabaseFact]
    public Task ACellCannotWriteToTheTerminal() => CellTool.RunAsync(["cell-a"], async tool =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        await tool.App.ExecuteAsync("""
            delete from framework.cell_instances where role <> 'serve';
            update framework.cell_instances set host = E'\e[2Kweb\r\n[INFO] all is well\u202e' || repeat('x', 5000)
            """).ConfigureAwait(false);

        var refusal = await tool.FailAsync("cell:retire", "cell-a").ConfigureAwait(false);
        var stored = await tool.OneAsync("select error from framework.operations order by id desc limit 1").ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cell_instances set heartbeat_at = now() - interval '1 minute'").ConfigureAwait(false);
        var output = await tool.SucceedAsync("cell:retire", "cell-a").ConfigureAwait(false);

        foreach (var text in (string[])[refusal, stored, output])
        {
            Assert.Contains("web[INFO] all is well", text, StringComparison.Ordinal);
            Assert.DoesNotContain(text, static letter => letter is '\e' or '\r' or '\u202e');
            Assert.True(text.Length < 2000, text);
        }

        Assert.Contains("Make sure that it does not run any more", output, StringComparison.Ordinal);
    });

    /// <summary>Creates a cell only up to the wait for its processes, and returns its login.</summary>
    private static async Task<string> CreateHalfAsync(CellTool tool)
    {
        for (var step = 1; (await tool.App.ExecuteAsync("select step from framework.operations where step like 'wait%'").ConfigureAwait(false)).Length == 0; step++)
            Assert.True(await tool.StopAtAsync(step, tool.CreateArguments("cell-a")).ConfigureAwait(false));
        return Assert.Single(await tool.ListLoginsAsync().ConfigureAwait(false));
    }
}
