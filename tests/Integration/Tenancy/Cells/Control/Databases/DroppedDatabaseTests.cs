using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases;
using Npgsql;
using System.Data;
using Xunit;
using DatabaseFacts = Larasharp.Framework.Tenancy.Servers.DatabaseFacts;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>
/// Somebody drops a database while a query reads all databases of the server. The query still sees the row, but the functions of
/// PostgreSQL look at the newest state and do not find the database. A transaction with an old snapshot makes this moment last.
/// </summary>
[Collection(CopyGroup.Name)]
public sealed class DroppedDatabaseTests(CopyServers servers)
{
    /// <summary>A sort order that a server only knows from the database that uses it.</summary>
    private const string Locale = "de-u-co-phonebk";

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQueryGoesOnWhenADatabaseDisappears(bool isDropped)
    {
        var server = await servers.GetHereAsync().ConfigureAwait(false);
        var victim = $"victim_{Guid.NewGuid():N}";
        await server.RunAsync("postgres", $"create database {victim} template template0 locale_provider icu icu_locale '{Locale}' locale 'C'", server.Control).ConfigureAwait(false);
        // Other tests give rights to the logins of the server at the same time, and one query lists only a few of them.
        var login = $"login_{victim}";
        await server.RunAsync("postgres", $"create role {login}; grant connect on database {victim} to {login}", server.Control).ConfigureAwait(false);
        var connection = new NpgsqlConnection(server.AddressOf("postgres", server.Control));
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(MoveCase.Token).ConfigureAwait(false);
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, MoveCase.Token).ConfigureAwait(false);
        await using var transactionLifetime = transaction.ConfigureAwait(false);
        var sql = ControlSql.On(new PostgresDatabaseDriver(), async (work, _) => await work(connection, transaction).ConfigureAwait(false));
        Assert.True(await sql.IsTrueAsync("find_new_database", MoveCase.Token, ("name", victim)).ConfigureAwait(false));
        if (isDropped)
            await server.RunAsync("postgres", $"drop database {victim}").ConfigureAwait(false);

        Assert.NotEmpty(await ListAsync("copy_locale", ("provider", "i"), ("locale", Locale)).ConfigureAwait(false));
        Assert.Empty(await ListAsync("copy_missing_locales", ("names", (string[])["C"])).ConfigureAwait(false));
        var facts = await DatabaseFacts.ListAsync(sql, [victim], new HashSet<string> { login }, MoveCase.Token).ConfigureAwait(false);
        string[] left = isDropped ? [] : [victim];
        Assert.Equal(left, facts.Select(static database => database.Name));
        Assert.Empty(await ListAsync("find_server_problems", ("databases", (string[])[victim])).ConfigureAwait(false));
        Assert.Equal(left, await ListAsync("list_open_databases", ("names", (string[])[victim])).ConfigureAwait(false));
        Assert.Equal([victim], await ListAsync("copy_connect_rights", ("login", login)).ConfigureAwait(false));
        Assert.Equal(
            left.Select(static name => $"rights on database {name} in database 'postgres'"),
            await ListAsync("list_login_objects", ("login", login)).ConfigureAwait(false));
        await transaction.RollbackAsync(MoveCase.Token).ConfigureAwait(false);
        if (!isDropped)
            await server.RunAsync("postgres", $"drop database {victim}").ConfigureAwait(false);
        await server.RunAsync("postgres", $"drop role {login}").ConfigureAwait(false);

        Task<List<string>> ListAsync(string name, params (string Name, object? Value)[] parameters) =>
            sql.ListAsync(name, static reader => reader.GetString(0), MoveCase.Token, parameters);
    }

    /// <summary>The server calculates the version of a sort order that it knows itself, and does not trust the one that a database stored.</summary>
    [DatabaseFact]
    public async Task AnOldVersionInAnotherDatabaseDoesNotCount()
    {
        var move = await servers.CreateFromAsync("template0 locale 'en_US.UTF-8'").ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"update pg_database set datcollversion = 'old' where datname = '{move.Source}'").ConfigureAwait(false);
        var session = await ServerSession.OpenAsync(move.Move.Source.Server with { Database = "postgres" }, move.Move.Id, MoveCase.Token).ConfigureAwait(false);
        await using var lifetime = session.ConfigureAwait(false);
        Assert.DoesNotContain("old", await session.ListAsync("copy_locale", MoveCase.Token, ("provider", "c"), ("locale", "en_US.UTF-8")).ConfigureAwait(false));
    }
}
