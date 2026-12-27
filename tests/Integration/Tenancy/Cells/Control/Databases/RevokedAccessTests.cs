using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>What one database revoked or used stays revoked or used after a way back.</summary>
public sealed class RevokedAccessTests(CopyServers servers) : IClassFixture<CopyServers>
{
    private static readonly PackageSql OAuthFiles = OAuthSql.Files.Single(static files => files.Driver == "pgsql");

    private const string Clients = "framework.oauth_clients";
    private const string Rows = """
        insert into framework.oauth_clients (id, name, redirect_uris, grant_types, first_party, is_dynamic, created_at, last_used_at)
            select name, name, '', '', false, false, now(), now() from unnest(array['good', 'bad']) as name;
        insert into framework.oauth_grants select name, client, 'alice', '', '', true, now(), now() + interval '1 year'
            from (values ('kept', 'good'), ('revoked', 'good'), ('gone', 'good'), ('of bad', 'bad'), ('of address', 'https://bad')) as grants (name, client);
        insert into framework.oauth_codes select name, 'kept', '', '', now() + interval '1 minute' from unnest(array['kept', 'used']) as name;
        insert into framework.oauth_refresh_tokens select name, 'kept', now() + interval '1 year' from unnest(array['kept', 'used']) as name;
        insert into framework.oauth_consents select 'alice', name, '', '', now() from unnest(array['good', 'withdrawn']) as name;
        insert into framework.oauth_requests select name, '', 'alice', 'good', '', '', '', null, '', '', true, now() + interval '1 minute' from unnest(array['open', 'taken']) as name
        """;

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackMakesNoAccessValidAgain(bool between)
    {
        var move = await CreateAsync(between).ConfigureAwait(false);
        Assert.Equal(["kept", "of address", "of bad", "revoked"], await FindActiveAsync("kept", "revoked", "of bad", "of address").ConfigureAwait(false));
        await move.FinishAsync().ConfigureAwait(false);
        await move.AskTargetAsync("""
            update framework.oauth_grants set revoked_at = '2026-01-02' where id = 'revoked';
            update framework.oauth_clients set revoked_at = '2026-01-02' where id = 'bad';
            insert into framework.oauth_clients (id, name, redirect_uris, grant_types, first_party, is_dynamic, created_at, last_used_at, revoked_at)
                values ('https://bad', '', '', '', false, false, now(), now(), now());
            update framework.oauth_codes set used_at = now() where hash = 'used';
            update framework.oauth_refresh_tokens set used_at = now() where hash = 'used';
            delete from framework.oauth_consents where client_id = 'withdrawn';
            delete from framework.oauth_requests where id_hash = 'taken';
            insert into framework.oauth_grants values ('new', 'good', 'alice', '', '', true, now(), now(), now());
            insert into framework.oauth_consents values ('alice', 'new', '', '', now())
            """).ConfigureAwait(false);
        var back = await move.StartBackAsync().ConfigureAwait(false);
        // An administrator revoked this in the old database, and the new one does not know it.
        await MoveCase.ChangeClosedAsync(move.From, move.Source, "update framework.oauth_grants set revoked_at = '2026-01-01' where id in ('gone', 'revoked')").ConfigureAwait(false);

        await KillSwitch.RepeatAsync(
            () => move.Copy.CopyRevocationsAsync(move.Move, back.Id, MoveCase.Token), 1, () => move.AssertOnePlaceAsync()).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);

        Assert.Equal(["kept"], await FindActiveAsync("kept", "revoked", "gone", "of bad", "of address", "new").ConfigureAwait(false));
        Assert.Equal(["2"], await move.AskSourceAsync("select count(*) from framework.oauth_grants where revoked_at = '2026-01-01'").ConfigureAwait(false));
        foreach (var table in (string[])["oauth_codes", "oauth_refresh_tokens"])
            Assert.Equal(["kept"], await move.AskSourceAsync($"select hash from framework.{table} where used_at is null").ConfigureAwait(false));
        Assert.Equal(["good"], await move.AskSourceAsync("select client_id from framework.oauth_consents").ConfigureAwait(false));
        Assert.Equal(["open"], await move.AskSourceAsync("select id_hash from framework.oauth_requests").ConfigureAwait(false));

        async Task<string[]> FindActiveAsync(params string[] grants)
        {
            List<string> active = [];
            foreach (var id in grants)
            {
                var rows = await move.AskSourceAsync(OAuthFiles.Read("find_active_grant").Replace("@id", $"'{id}'", StringComparison.Ordinal)).ConfigureAwait(false);
                if (rows.Length > 0)
                    active.Add(id);
            }

            return [.. active.Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>OAuth is optional, and the new version can be the first one that has it. Only a revoked client needs no row to have access.</summary>
    [DatabaseFact]
    public async Task ADatabaseThatCannotTakeARevocationIsRefused()
    {
        var move = await CreateAsync(between: false).ConfigureAwait(false);
        await move.FinishAsync().ConfigureAwait(false);
        await move.AskTargetAsync("update framework.oauth_grants set revoked_at = now(); update framework.oauth_refresh_tokens set used_at = now()").ConfigureAwait(false);
        var back = await move.StartBackAsync().ConfigureAwait(false);
        await MoveCase.ChangeClosedAsync(move.From, move.Source, $"""
            drop table {Clients}, framework.oauth_grants, framework.oauth_codes, framework.oauth_refresh_tokens, framework.oauth_consents, framework.oauth_requests
            """).ConfigureAwait(false);
        await CopyAsync().ConfigureAwait(false);

        await MoveCase.ChangeClosedAsync(move.To, move.Target, $"update {Clients} set revoked_at = now() where id = 'bad'").ConfigureAwait(false);
        await RefuseAsync($"Database '{move.Source}' has no table {Clients}, but 1 of its rows in database '{move.Target}' revoke access.").ConfigureAwait(false);

        await MoveCase.ChangeClosedAsync(move.From, move.Source, $"set role {move.From.CellA}; create table {Clients} (id text primary key)").ConfigureAwait(false);
        await RefuseAsync($"The table {Clients} of database '{move.Source}' has no column ").ConfigureAwait(false);

        await MoveCase.ChangeClosedAsync(move.To, move.Target, $"create trigger fire before insert on {Clients} for each row execute function suppress_redundant_updates_trigger()").ConfigureAwait(false);
        await RefuseAsync($"The table {Clients} of database '{move.Target}' has the trigger fire").ConfigureAwait(false);

        Task CopyAsync() => move.Copy.CopyRevocationsAsync(move.Move, back.Id, MoveCase.Token);

        async Task RefuseAsync(string reason)
        {
            Assert.Contains(reason, (await Assert.ThrowsAsync<TenancyException>(CopyAsync).ConfigureAwait(false)).Message, StringComparison.Ordinal);
            await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.Control).ConfigureAwait(false);
        }
    }

    /// <summary>Without the table in the new database, everything that it revoked would silently be valid again.</summary>
    [DatabaseTheory]
    [InlineData("framework.revoked_tokens")]
    [InlineData("framework.oauth_refresh_tokens")]
    [InlineData("framework.oauth_consents")]
    public async Task ATableThatTheNewDatabaseLostIsRefused(string table)
    {
        var move = await CreateAsync(between: false).ConfigureAwait(false);
        await move.FinishAsync().ConfigureAwait(false);
        await move.AskTargetAsync($"alter table {table} rename to lost").ConfigureAwait(false);
        var back = await move.StartBackAsync().ConfigureAwait(false);

        var error = await Assert.ThrowsAsync<TenancyException>(() => move.Copy.CopyRevocationsAsync(move.Move, back.Id, MoveCase.Token)).ConfigureAwait(false);

        Assert.StartsWith($"Database '{move.Target}' has no table {table} any more, so nobody knows what was revoked there.", error.Message, StringComparison.Ordinal);
        await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.Control).ConfigureAwait(false);
    }

    private async Task<MoveCase> CreateAsync(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await move.AskSourceAsync(OAuthFiles.Read("migrations.1_create_oauth_tables").Split("-- +migrate Down")[0]).ConfigureAwait(false);
        await move.AskSourceAsync(Rows).ConfigureAwait(false);
        return move;
    }
}
