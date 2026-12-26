using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>A cell can write anything into its own database, and the control login has more rights than the cell.</summary>
[Collection(CopyGroup.Name)]
public sealed class HostileTests(CopyServers servers)
{
    /// <summary>The name of the trigger contains what stands before a condition, and a second statement.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANameNeverBecomesAStatement(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        var role = HostileSchema.NameRole(move.Source);
        foreach (var server in (CopyServer[])[servers.Here, servers.There])
            await server.RunAsync("postgres", $"create role {role}").ConfigureAwait(false);
        await move.AskSourceAsync(HostileSchema.WriteNames(move.Source)).ConfigureAwait(false);

        await AssertSilentAsync(move).ConfigureAwait(false);

        await move.From.RunAsync("postgres", $"drop database {move.Source} with (force)").ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"drop database {move.Target} with (force)").ConfigureAwait(false);
        foreach (var server in (CopyServer[])[servers.Here, servers.There])
            await server.RunAsync("postgres", $"drop role {role}").ConfigureAwait(false);
    }

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoFunctionOfTheTenantGetsTheRightsOfTheControlLogin(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await move.AskSourceAsync(HostileSchema.Code).ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"alter database {move.Source} set search_path = public, pg_catalog").ConfigureAwait(false);
        await AssertSilentAsync(move).ConfigureAwait(false);
    }

    /// <summary>The driver itself divides a text at its semicolons, and the session must not let it.</summary>
    [DatabaseFact]
    public async Task ASecondStatementIsRefused()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        var session = await ServerSession.OpenAsync(move.Move.Source.Server, move.Move.Id, MoveCase.Token).ConfigureAwait(false);
        await using var lifetime = session.ConfigureAwait(false);
        const string Two = "select 'a'; delete from public.notes";
        foreach (var use in (Func<Task>[])[() => session.ExecuteAsync(Two, MoveCase.Token), () => session.ReadAsync(Two, MoveCase.Token)])
            Assert.Equal(PostgresErrorCodes.SyntaxError, (await Assert.ThrowsAsync<PostgresException>(use).ConfigureAwait(false)).SqlState);
        Assert.Equal(["100"], await move.AskSourceAsync("select count(*) from notes").ConfigureAwait(false));
    }

    /// <summary>The control login reads and writes the table of the revoked tokens on the way back, so this table must have no code.</summary>
    [DatabaseTheory]
    [InlineData(HostileSchema.TokenCode, new[] { "has row level security", "the trigger fire", "the rule tell", "the constraint revoked_tokens_token_id_check", "the column extra", "the index framework.lower_id" })]
    [InlineData(HostileSchema.TokenView, new[] { "is not a normal table" })]
    public async Task ATableOfRevokedTokensWithCodeIsRefused(string sql, string[] reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.AskSourceAsync($"{HostileSchema.Code}{sql}").ConfigureAwait(false);
        await move.FinishAsync().ConfigureAwait(false);
        var back = await move.StartBackAsync().ConfigureAwait(false);

        await RefuseAsync(move.Target).ConfigureAwait(false);
        // Only the old database still has the code now.
        await MoveCase.ChangeClosedAsync(move.To, move.Target, $"""
            set role {move.To.CellB};
            drop schema framework cascade;
            create schema framework;
            create table framework.revoked_tokens (token_id text primary key, expires_at timestamptz not null);
            insert into framework.revoked_tokens values ('new', '2031-01-01')
            """).ConfigureAwait(false);
        await RefuseAsync(move.Source).ConfigureAwait(false);

        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        foreach (var database in (string[])[move.Source, move.Target])
        {
            if (database == move.Target)
                await move.To.RunAsync("postgres", $"alter database {database} allow_connections true").ConfigureAwait(false);
            Assert.Equal(["False"], await move.To.RunAsync(database, HostileSchema.Alarm).ConfigureAwait(false));
        }

        async Task RefuseAsync(string database)
        {
            var refusal = await Assert.ThrowsAsync<TenancyException>(() => move.Copy.CopyRevocationsAsync(move.Move, back.Id, MoveCase.Token)).ConfigureAwait(false);
            Assert.Contains($"database '{database}'", refusal.Message, StringComparison.Ordinal);
            foreach (var reason in reasons)
                Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A name with these characters could clear the terminal and write a false line.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANameNeverControlsTheTerminal(bool between)
    {
        const string Fake = "\u001b[2J\nTenant 'acme' is open.";
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await move.AskSourceAsync($"""create policy "{Fake}" on notes to {move.From.CellA} using (true)""").ConfigureAwait(false);
        await RefuseAsync("the policy \"[2JTenant 'acme' is open.\"").ConfigureAwait(false);

        // Only the first server allows prepared transactions.
        if (between)
            return;
        await move.AskSourceAsync($"""drop policy "{Fake}" on notes""").ConfigureAwait(false);
        await move.AskSourceAsync($"""begin; prepare transaction '{Fake.Replace("'", "''", StringComparison.Ordinal)}'""").ConfigureAwait(false);
        await RefuseAsync("has the prepared transaction '[2JTenant 'acme' is open.'").ConfigureAwait(false);
        await move.AskSourceAsync($"rollback prepared '{Fake.Replace("'", "''", StringComparison.Ordinal)}'").ConfigureAwait(false);

        async Task RefuseAsync(string expected)
        {
            var message = (await Assert.ThrowsAsync<TenancyException>(() => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false)).Message;
            Assert.Contains(expected, message, StringComparison.Ordinal);
            Assert.DoesNotContain('\u001b', message);
            Assert.DoesNotContain("\nTenant", message, StringComparison.Ordinal);
        }
    }

    private static async Task AssertSilentAsync(MoveCase move)
    {
        await move.CopyAllAsync().ConfigureAwait(false);
        Assert.Equal(["False"], await move.To.RunAsync(move.Target, HostileSchema.Alarm).ConfigureAwait(false));
        await move.AssertNothingLeftAsync().ConfigureAwait(false);
    }
}
