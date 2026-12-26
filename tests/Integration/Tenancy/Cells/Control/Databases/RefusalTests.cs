using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

[Collection(CopyGroup.Name)]
public sealed class RefusalTests(CopyServers servers)
{
    /// <summary>What a copy would lose is named before the move changes anything.</summary>
    /// <param name="between">True for a copy to the other server.</param>
    /// <param name="sql">What an administrator does in the source. A, B, C and R mean the two cells, the control login and the reader.</param>
    /// <param name="reason">A part of the message.</param>
    [DatabaseTheory]
    [InlineData(false, "alter table notes owner to postgres", "table public.notes belongs to the login \"postgres\". Run: alter table public.notes owner to")]
    [InlineData(false, "grant select on pg_catalog.pg_authid to {R}", "the rights of table pg_authid were changed")]
    [InlineData(false, "grant select on information_schema.tables to {R}", "the rights of view information_schema.tables were changed")]
    [InlineData(false, "grant select on notes to {R} with grant option; set role {R}; grant select on notes to {C}", "given by \"reader")]
    [InlineData(false, "create publication p for table notes", "the publication \"p\"")]
    [InlineData(false, "create subscription s connection 'host=none' publication p with (connect = false, slot_name = none)", "the subscription \"s\"")]
    [InlineData(false, "create extension postgres_fdw; create server far foreign data wrapper postgres_fdw", "the foreign server \"far\"")]
    [InlineData(false, "create function e() returns event_trigger language plpgsql as 'begin end'; alter function e() owner to {A}; create event trigger et on ddl_command_start execute function e()", "the event trigger \"et\"")]
    [InlineData(false, "create policy mine on notes to {A} using (true)", "the policy \"mine\" on public.notes names the login")]
    [InlineData(false, "alter default privileges for role {R} grant select on tables to {A}", "has default privileges")]
    [InlineData(false, "alter default privileges for role {A} grant select on large objects to {R}", "has default privileges")]
    [InlineData(false, "alter table notes enable row level security; alter table notes force row level security", "needs BYPASSRLS")]
    [InlineData(false, "revoke select on notes from {A}", "may not read public.notes")]
    [InlineData(true, "create sequence s; alter sequence s owner to {A}; revoke select on s from {A}", "may not read public.s,")]
    [InlineData(false, "create schema own authorization {A}; revoke usage on schema own from {A}", "may not use the schema \"own\"")]
    [InlineData(false, "select lo_create(77); alter large object 77 owner to {A}; revoke select on large object 77 from {A}", "may not read the large object 77")]
    [InlineData(false, "update pg_index set indisvalid = false where indexrelid = 'notes_pkey'::regclass", "the index public.notes_pkey is not valid")]
    [InlineData(false, "create collation i (provider = icu, locale = 'de'); alter collation i owner to {A}; update pg_collation set collversion = '1' where collname = 'i'", "the collation public.i has another version")]
    [InlineData(false, "update pg_database set datcollversion = '1' where datname = current_database()", "refresh collation version")]
    [InlineData(false, "do $$ begin execute format('alter role {R} in database %I set work_mem = 100', current_database()); end $$", "has own settings in this database")]
    [InlineData(false, "do $$ begin execute format('alter database %I set log_statement = ''all''', current_database()); end $$", "may not write the setting \"log_statement\"")]
    [InlineData(false, "do $$ begin execute format('grant temporary on database %I to {R}', current_database()); end $$", "Other logins have rights on database")]
    [InlineData(false, "do $$ begin execute format('grant create on database %I to {A} with grant option', current_database()); end $$", "a login may give them to others")]
    [InlineData(false, "do $$ begin execute format('alter database %I owner to postgres', current_database()); end $$", "owner to \"control_")]
    [InlineData(false, "grant select on notes to {B}", "of the new cell has rights in it already")]
    [InlineData(true, "create role {R}_local; grant select on notes to {R}_local", "does not exist on the other server")]
    [InlineData(true, "create role {R}_policy; create policy theirs on notes to {R}_policy using (true)", "does not exist on the other server")]
    [InlineData(true, "create extension pageinspect", "only an administrator can install the extension \"pageinspect\"")]
    [InlineData(true, "create extension citext; update pg_extension set extversion = '0.1' where extname = 'citext'", "alter extension \"citext\" update")]
    [InlineData(true, "create extension citext; update pg_extension set extname = 'unknown' where extname = 'citext'", "does not have the extension \"unknown\"")]
    [InlineData(true, "create table o (id bigint references notes); alter table o owner to {A}; alter table o disable trigger all", "a foreign key check of")]
    [InlineData(true, "comment on schema public is 'mine'", "the schema public is missing")]
    [InlineData(true, "drop schema public cascade", "the schema public is missing")]
    public async Task ALossIsRefusedFirst(bool between, string sql, string reason)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await move.From.RunAsync(move.Source, sql
            .Replace("{A}", move.From.CellA, StringComparison.Ordinal)
            .Replace("{B}", move.From.CellB, StringComparison.Ordinal)
            .Replace("{C}", move.From.Control, StringComparison.Ordinal)
            .Replace("{R}", servers.Reader, StringComparison.Ordinal)).ConfigureAwait(false);
        try
        {
            var refusal = await Assert.ThrowsAsync<TenancyException>(() => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
            await move.AssertSourceWorksAsync().ConfigureAwait(false);
        }
        finally
        {
            await RemoveAsync(move).ConfigureAwait(false);
        }
    }

    [DatabaseFact]
    public async Task ALoginThatNoRightStopsIsRefused()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await RefuseAsync($"alter role {move.From.CellA} superuser", $"alter role {move.From.CellA} nosuperuser", "is a superuser").ConfigureAwait(false);
        await RefuseAsync(
            $"grant connect on database {move.Source} to {servers.Reader}; grant {servers.Reader} to {move.From.CellA}",
            $"revoke all on database {move.Source} from {servers.Reader}; revoke {servers.Reader} from {move.From.CellA}",
            "Other logins have rights").ConfigureAwait(false);
        await RefuseAsync(
            $"revoke {move.From.CellA} from {move.From.Control} granted by {move.From.Control}",
            $"grant {move.From.CellA} to {move.From.Control} with inherit true, set true",
            "may not act for the login",
            move.From.Control).ConfigureAwait(false);

        async Task RefuseAsync(string change, string undo, string reason, string? login = null)
        {
            await move.From.RunAsync("postgres", change, login).ConfigureAwait(false);
            foreach (var step in (Func<Task>[])[() => move.Copy.InspectAsync(move.Move, MoveCase.Token), () => move.Copy.FenceAsync(move.Move, MoveCase.Token)])
                Assert.Contains(reason, (await Assert.ThrowsAsync<TenancyException>(step).ConfigureAwait(false)).Message, StringComparison.Ordinal);
            await move.From.RunAsync("postgres", undo, login).ConfigureAwait(false);
            await move.AssertSourceWorksAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The restore needs a login that has no other rights.</summary>
    [DatabaseFact]
    public async Task AControlLoginThatMayNotCreateALoginIsRefused()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"alter role {move.To.Control} nocreaterole").ConfigureAwait(false);
        var refusal = await Assert.ThrowsAsync<TenancyException>(() => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"alter role {move.To.Control} createrole").ConfigureAwait(false);
        Assert.Contains("may not create a login", refusal.Message, StringComparison.Ordinal);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    [DatabaseFact]
    public async Task APreparedTransactionStopsTheMove()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true, isBack: true).ConfigureAwait(false);
        await move.AskSourceAsync("begin; insert into notes (body) values ('later'); prepare transaction 'waiting'").ConfigureAwait(false);

        foreach (var step in (Func<Task>[])[() => move.Copy.InspectAsync(move.Move, MoveCase.Token), () => move.Copy.FenceAsync(move.Move, MoveCase.Token)])
            Assert.Contains("prepared transaction 'waiting'", (await Assert.ThrowsAsync<TenancyException>(step).ConfigureAwait(false)).Message, StringComparison.Ordinal);

        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.AskSourceAsync("commit prepared 'waiting'").ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    /// <summary>A step that does not know a database never changes it.</summary>
    [DatabaseFact]
    public async Task ADatabaseOfSomebodyElseStays()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"create database {move.Target}", move.From.Control).ConfigureAwait(false);
        await RefuseAsync("already a database", () => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("not an unused copy", () => move.Copy.DropCopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("did not close", () => move.Copy.CopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"drop database {move.Target}", move.From.Control).ConfigureAwait(false);

        move.StartAgain();
        await move.CopyAllAsync().ConfigureAwait(false);
        await RefuseAsync("does not use database", () => move.Copy.DropSourceAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        var other = move.Move with { Id = Guid.CreateVersion7() };
        await RefuseAsync("Another move uses", () => move.Copy.FenceAsync(other, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("did not close", () => move.Copy.OpenAsync(other, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("not an unused copy", () => move.Copy.DropCopyAsync(other, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("not a complete copy", () => move.Copy.KeepAsync(other, MoveCase.Token)).ConfigureAwait(false);

        await move.Copy.KeepAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await RefuseAsync("not an unused copy", () => move.Copy.DropCopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("not an unused copy", () => move.Copy.UndoAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.CellA).ConfigureAwait(false);
        await move.Copy.UndoAsync(other, MoveCase.Token).ConfigureAwait(false);
        await RefuseAsync("did not close", () => move.Copy.DropSourceAsync(other, MoveCase.Token)).ConfigureAwait(false);
        Assert.Equal(["100"], await move.AskTargetAsync("select count(*) from notes").ConfigureAwait(false));

        static async Task RefuseAsync(string reason, Func<Task> step) =>
            Assert.Contains(reason, (await Assert.ThrowsAsync<TenancyException>(step).ConfigureAwait(false)).Message, StringComparison.Ordinal);
    }

    /// <summary>An administrator made objects that keep their roles, so the database goes first.</summary>
    private async Task RemoveAsync(MoveCase move)
    {
        await move.From.RunAsync(move.Source, "do $$ begin if exists (select 1 from pg_subscription where subname = 's') then drop subscription s; end if; end $$").ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"drop database {move.Source} with (force)").ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"drop role if exists {servers.Reader}_local, {servers.Reader}_policy").ConfigureAwait(false);
    }
}
