using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Moves;
using Larasharp.Framework.Tenancy.Tenants;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>What stops a move before it closes the tenant.</summary>
[Trait("Category", "Integration")]
public sealed class MoveCheckTests
{
    private const string SameKeys = "update framework.cells set description = jsonb_set(description, '{keys,JWT_SECRET}', '[\"same\"]')";

    private const string UnknownInChain = """
        insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at)
        select gen_random_uuid(), 'database', 'cell-a:mail', jsonb_build_object('isolation', id, 'job', 'App.Known', 'chain', '[{"job":"App.Known","chainCatch":{"job":"App.Gone"}}]'::jsonb), '', now() from framework.tenants;
        update framework.cells set description = jsonb_set(description, '{jobs}', '["App.Known"]')
        """;

    /// <summary>Each change breaks one thing, and the next statement repairs it. All of them share one installation, because nothing may change.</summary>
    private static readonly (string Break, string Repair, string Expected)[] Problems =
    [
        ("update framework.cells set status = 'draining' where name = 'cell-b'", "update framework.cells set status = 'active'", "Cell 'cell-b' is draining, and only an active cell takes tenants."),
        ("update framework.cells set version_line = '0.9' where name = 'cell-b'", "update framework.cells set version_line = '1.1' where name = 'cell-b'", "Cell 'cell-b' has version 0.9, which is older than 1.0 in cell 'cell-a'."),
        ("update framework.cells set description = jsonb_set(description, '{keys,JWT_SECRET}', '[\"other\"]') where name = 'cell-a'", SameKeys, "Cell 'cell-b' does not know the key with which cell 'cell-a' writes for JWT_SECRET. First add this key there to JWT_PREVIOUS_SECRETS."),
        ("update framework.cells set description = jsonb_set(description, '{keys,JWT_SECRET}', '[\"same\", \"old\"]') where name = 'cell-a'", SameKeys, "Cell 'cell-b' does not know 1 of the previous keys that cell 'cell-a' accepts for JWT_SECRET. Go on only when no data, link or token needs it any more. In that case remove the old keys from cell 'cell-a' too. Otherwise add them to cell 'cell-b'."),
        ("update framework.cells set description = jsonb_set(description, '{keys,JWT_SECRET}', '[\"new\", \"same\"]') where name = 'cell-b'", SameKeys, "Cell 'cell-a' does not know the key with which cell 'cell-b' writes for JWT_SECRET."),
        ("create table saved as select id, description from framework.cells; update framework.cells set description = null where name = 'cell-b'", "update framework.cells set description = saved.description from saved where saved.id = cells.id", "Cell 'cell-b' has no complete description"),
        ("update framework.cells set description = description - 'jobs' where name = 'cell-b'", "update framework.cells set description = saved.description from saved where saved.id = cells.id", "so nobody knows its keys, jobs and migrations. Start version "),
        ("update framework.cells set description = jsonb_set(description, '{migrations,tenant,0,checksum}', '\"changed\"') where name = 'cell-b'", "update framework.cells set description = saved.description from saved where saved.id = cells.id", "but it is not one of the first migrations of cell 'cell-b', or its text is different there."),
        ("update framework.cells set description = jsonb_set(description, '{migrations,tenant}', '[]') where name = 'cell-b'", "update framework.cells set description = saved.description from saved where saved.id = cells.id", "but it is not one of the first migrations of cell 'cell-b'"),
        (UnknownInChain, "delete from framework.failed_jobs; update framework.cells set description = saved.description from saved where saved.id = cells.id", "Cell 'cell-b' does not know these jobs that wait or failed for the tenant: 'App.Gone'."),
        ("update framework.cell_instances set heartbeat_at = now() - interval '31 seconds' where role = 'queue' and cell_id = (select id from framework.cells where name = 'cell-b')", "update framework.cell_instances set heartbeat_at = now() + interval '1 hour'", "No process of cell 'cell-b' with version 1.0.0 answers for: queue."),
        ("update framework.cell_instances set state = 'stopping' where role = 'serve' and cell_id = (select id from framework.cells where name = 'cell-a')", "update framework.cell_instances set state = 'running'", "No process of cell 'cell-a' with version 1.0.0 answers for: serve."),
        ("update framework.cell_instances set version = '0.9.9'", "update framework.cell_instances set version = '1.0.0'", "with version 1.0.0 answers for: serve, queue, schedule."),
        ("alter role {b} nologin", "alter role {b} login", "may not log in"),
        ("alter role {b} superuser", "alter role {b} nosuperuser", "has one of the attributes superuser"),
        ("alter role {a} createdb", "alter role {a} nocreatedb", "of cell 'cell-a' has one of the attributes superuser, createdb"),
        ("update framework.cells set description = jsonb_set(description, '{keys}', jsonb_build_object(chr(27) || '[2J' || chr(10) || 'FAKED', jsonb_build_array('one'))) where name = 'cell-a'", "update framework.cells set description = saved.description from saved where saved.id = cells.id", "for [2JFAKED."),
        ("update framework.tenants set status = 'provisioning'", "update framework.tenants set status = 'active'", "Tenant 'acme' is not finished yet, so it cannot move."),
    ];

    [DatabaseFact]
    public Task AMoveThatCannotEndWellNeverCloses() => TwoCells.RunAsync(async cells =>
    {
        const string State = "select revision, (select count(*) from framework.tenant_moves), (select move_id from framework.tenants) from framework.cell_routing";
        var before = await cells.App.ExecuteAsync(State).ConfigureAwait(false);
        foreach (var (change, repair, expected) in Problems)
        {
            await cells.App.ExecuteAsync(Name(change)).ConfigureAwait(false);
            await AssertRefusedAsync(expected, "acme", "--to=cell-b").ConfigureAwait(false);
            await cells.App.ExecuteAsync(Name(repair)).ConfigureAwait(false);
        }

        await AssertRefusedAsync("Tenant 'acme' is already in cell 'cell-a'.", "acme", "--to=cell-a").ConfigureAwait(false);
        await AssertRefusedAsync("There is no cell 'cell-c'.", "acme", "--to=cell-c").ConfigureAwait(false);
        await AssertRefusedAsync("There is no tenant 'nobody'.", "nobody", "--to=cell-b").ConfigureAwait(false);
        await AssertRefusedAsync("Tenant 'acme' has no finished move, so there is no way back.", "acme", "--back", "--discard-changes").ConfigureAwait(false);

        await AssertRefusedAsync("There is no tenant 'nobody'.", "nobody", "--back", "--discard-changes").ConfigureAwait(false);
        Assert.Contains("There is no tenant 'nobody'.", (await cells.Cell.Control.RunAsync("tenant:drop-copy", "nobody").ConfigureAwait(false)).Output, StringComparison.Ordinal);
        Assert.Contains("Tenant 'acme' has no old database", (await cells.Cell.Control.RunAsync("tenant:drop-copy", "acme").ConfigureAwait(false)).Output, StringComparison.Ordinal);

        // The cell owns the table of its migrations, and can write everything into it.
        await cells.AskAsync("insert into public.migrations (name, checksum, batch) values (chr(27) || '[2J' || chr(10) || 'faked', 'x', 1)").ConfigureAwait(false);
        await AssertRefusedAsync("The migration '[2Jfaked' ran for the tenant", "acme", "--to=cell-b").ConfigureAwait(false);

        await cells.AssertServedByAsync("cell-a", "first").ConfigureAwait(false);
        Assert.Single(await cells.DatabasesAsync().ConfigureAwait(false));

        string Name(string sql) => sql.Replace("{a}", cells.Cell.Login.Name, StringComparison.Ordinal).Replace("{b}", cells.LoginB, StringComparison.Ordinal);

        async Task AssertRefusedAsync(string expected, params string[] arguments)
        {
            var (code, output) = await cells.Cell.Control.RunAsync(["tenant:move", .. arguments]).ConfigureAwait(false);
            Assert.True(code == CommandExitCodes.Failure, $"{expected}\n{output}");
            Assert.Contains(expected, output, StringComparison.Ordinal);
            Assert.DoesNotContain("\u001b[2J", output, StringComparison.Ordinal);
            Assert.Equal(before, await cells.App.ExecuteAsync(State).ConfigureAwait(false));
            Assert.Empty(await cells.App.ExecuteAsync("select 1 from framework.operations where status in ('running', 'broken')").ConfigureAwait(false));
        }
    });

    [DatabaseTheory]
    [InlineData("Use either --to=<cell>, or --back with --discard-changes.")]
    [InlineData("Use either --to=<cell>, or --back with --discard-changes.", "--back", "--to=cell-b")]
    [InlineData("Use either --to=<cell>, or --back with --discard-changes.", "--to=cell-b", "--discard-changes")]
    [InlineData("The limits must be whole numbers from 1 to 1440.", "--to=cell-b", "--drain-limit=0")]
    [InlineData("The limits must be whole numbers from 1 to 1440.", "--to=cell-b", "--prepare-limit=soon")]
    [InlineData("--prepare-limit has no meaning with --back, because a way back runs no cell:prepare.", "--back", "--discard-changes", "--prepare-limit=5")]
    public Task OptionsThatDoNotFitAreRefused(string expected, params string[] options) => CellApp.RunAsync(async app =>
    {
        var (code, output) = await new ControlApp(app, new DatabasesPart(), new TenantsPart(), new MovesPart())
            .RunAsync(["tenant:move", "acme", .. options]).ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Invalid, code);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Empty(await app.ExecuteAsync("select 1 from framework.operations").ConfigureAwait(false));
    });
}
