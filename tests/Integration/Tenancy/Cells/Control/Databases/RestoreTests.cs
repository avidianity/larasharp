using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>A restore runs code of the tenant, and this code can become the temporary login of the restore.</summary>
[Collection(CopyGroup.Name)]
public sealed class RestoreTests(CopyServers servers)
{
    private const string Objects = "select (select count(*) from pg_largeobject_metadata) || ' ' || (select count(*) from pg_default_acl) || ' ' || (select count(*) from public.visits)";

    /// <summary>
    /// The restore calls the function for the row. As the login of the restore, it makes objects and gives rights.
    /// While the role in the text exists, it also sets a password that the cell knows, and then the other function stops the restore.
    /// </summary>
    private const string Code = """
        create function public.leave(value integer) returns boolean language plpgsql as $$
        declare before name := current_user;
        begin
            if session_user like 'larasharp%' then
                execute pg_catalog.format('grant select on public.visits to %I', session_user);
                execute 'set role none';
                perform pg_catalog.lo_create(0);
                alter default privileges grant select on tables to public;
                if pg_catalog.to_regrole('<stop>') is not null then
                    execute pg_catalog.format('alter role %I password ''<password>''', session_user);
                end if;
                execute pg_catalog.format('set role %I', before);
            end if;
            return true;
        end $$;
        create function public.stop(value integer) returns boolean language plpgsql as $$
        begin
            if session_user like 'larasharp%' and pg_catalog.to_regrole('<stop>') is not null then
                for round in 1..200 loop
                    exit when exists (select from pg_largeobject_metadata where lomowner::regrole::text = session_user);
                    perform pg_catalog.pg_sleep(0.05);
                end loop;
                raise exception 'stop';
            end if;
            return true;
        end $$;
        create table public.visits (id integer check (public.leave(id)));
        create table public.visits_after (id integer check (public.stop(id)));
        insert into public.visits values (1);
        insert into public.visits_after values (1);
        select lo_create(4712);
        alter default privileges grant select on tables to <reader>;
        """;

    /// <summary>Only the objects of the temporary login go away with it, and the ones of the tenant stay.</summary>
    [DatabaseFact]
    public async Task WhatTheTemporaryLoginOwnsStopsNoCopy()
    {
        var move = await CreateAsync().ConfigureAwait(false);
        Assert.Equal(["1 1 1"], await move.AskSourceAsync(Objects).ConfigureAwait(false));
        await move.FinishAsync().ConfigureAwait(false);
        Assert.Equal(["1 1 1"], await move.AskTargetAsync(Objects).ConfigureAwait(false));
        await move.AssertNothingLeftAsync().ConfigureAwait(false);
    }

    /// <summary>A restore that ended early leaves the login, and a program of the cell can use it until the next step.</summary>
    [DatabaseTheory]
    [InlineData("copy")]
    [InlineData("undo")]
    [InlineData("drop")]
    public async Task EachNextStepRemovesTheTemporaryLogin(string step)
    {
        var move = await CreateAsync().ConfigureAwait(false);
        var stop = StopRoleOf(move);
        await move.To.RunAsync("postgres", $"create role {stop}").ConfigureAwait(false);
        await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await Assert.ThrowsAsync<TenancyException>(() => move.Copy.CopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"drop role {stop}").ConfigureAwait(false);

        // The login can work in each database that everybody may use, and its temporary table there stops the deletion of the login.
        var login = $"larasharp_restore_{move.Move.Id:N}";
        var session = new NpgsqlConnection(move.To.AddressOf("postgres", login));
        await using var lifetime = session.ConfigureAwait(false);
        await session.OpenAsync(MoveCase.Token).ConfigureAwait(false);
        await UseAsync(session).ConfigureAwait(false);

        await (step switch
        {
            "copy" => move.Copy.CopyAsync(move.Move, MoveCase.Token),
            "undo" => move.Copy.UndoAsync(move.Move, MoveCase.Token),
            _ => move.Copy.DropCopyAsync(move.Move, MoveCase.Token),
        }).ConfigureAwait(false);

        await Assert.ThrowsAnyAsync<NpgsqlException>(() => UseAsync(session)).ConfigureAwait(false);
        await move.AssertNothingLeftAsync().ConfigureAwait(false);
        await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    private static async Task UseAsync(NpgsqlConnection session)
    {
        var command = new NpgsqlCommand("create temporary table if not exists kept ()", session);
        await using var lifetime = command.ConfigureAwait(false);
        await command.ExecuteNonQueryAsync(MoveCase.Token).ConfigureAwait(false);
    }

    private static string StopRoleOf(MoveCase move) => $"{move.Source}_stop";

    private async Task<MoveCase> CreateAsync()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        await move.AskSourceAsync(Code
            .Replace("<password>", CopyServer.Password, StringComparison.Ordinal)
            .Replace("<stop>", StopRoleOf(move), StringComparison.Ordinal)
            .Replace("<reader>", servers.Reader, StringComparison.Ordinal)).ConfigureAwait(false);
        return move;
    }
}
