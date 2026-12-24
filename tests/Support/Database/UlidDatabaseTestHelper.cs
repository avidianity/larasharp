using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation.Contracts;
using Xunit;

namespace Larasharp.Tests.Support.Database;

public static class UlidDatabaseTestHelper
{
    public static async Task<Ulid> VerifyRoundTripAsync<TRow>(
        IDatabaseDriver driver,
        DatabaseConnectionOptions options,
        string createTableSql,
        Func<Ulid, Ulid?, string, TRow> createRow,
        Func<IDatabaseConnection, Ulid, Task> verifySchema,
        CancellationToken token)
        where TRow : ISqlRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(createRow);
        ArgumentNullException.ThrowIfNull(verifySchema);
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { [driver.Name] = driver };
        var manager = new DatabaseManager(drivers, options, AppContext.BaseDirectory);
        await using var lifetime = manager.ConfigureAwait(false);
        var db = manager.Connection();
        await db.ExecuteAsync(SqlQuery.Raw(createTableSql), token).ConfigureAwait(false);

        var id1 = Ulid.New();
        var id2 = Ulid.New();

        await db.ExecuteAsync($"insert into ulid_items (id, parent_id, label) values ({id1}, {(Ulid?)null}, {"first"})", token).ConfigureAwait(false);
        await db.ExecuteAsync($"insert into ulid_items (id, parent_id, label) values ({id2}, {id1}, {"second"})", token).ConfigureAwait(false);

        var stored = await db.ScalarAsync<string>($"select id from ulid_items where id = {id1}", token).ConfigureAwait(false);
        Assert.Equal(id1.ToString(), stored);
        Assert.All(stored!, static ch => Assert.False(char.IsUpper(ch)));

        Assert.Equal(id1, await db.ScalarAsync<Ulid>($"select id from ulid_items where id = {id1}", token).ConfigureAwait(false));
        Assert.Null(await db.ScalarAsync<Ulid?>($"select parent_id from ulid_items where id = {id1}", token).ConfigureAwait(false));
        Assert.Equal(id1, await db.ScalarAsync<Ulid?>($"select parent_id from ulid_items where id = {id2}", token).ConfigureAwait(false));

        var rows = await db.QueryAsync<TRow>($"select id, parent_id, label from ulid_items order by id", token).ConfigureAwait(false);
        Assert.Equal(2, rows.Count);
        Assert.Equal(createRow(id1, null, "first"), rows[0]);
        Assert.Equal(createRow(id2, id1, "second"), rows[1]);

        var manual = await db.QueryAsync(
            $"select id, parent_id from ulid_items where id = {id2}",
            static reader => (Id: reader.Get<Ulid>(0), NamedId: reader.Get<Ulid>("id"), Parent: reader.GetNullable<Ulid>("parent_id")),
            token).ConfigureAwait(false);
        Assert.Single(manual);
        Assert.Equal(id2, manual[0].Id);
        Assert.Equal(id2, manual[0].NamedId);
        Assert.Equal(id1, manual[0].Parent);

        await verifySchema(db, id1).ConfigureAwait(false);

        var checker = new DatabaseRuleChecker(db, manager);
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("ulid_items", "id", id1, null, null, null, null), token).ConfigureAwait(false));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("ulid_items", "id", Ulid.New(), null, null, null, null), token).ConfigureAwait(false));
        return id1;
    }
}
