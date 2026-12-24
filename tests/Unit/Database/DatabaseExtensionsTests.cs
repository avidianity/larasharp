using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap.Console.Commands.Database;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Npgsql;
using System.Collections;
using System.Data;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed partial class DatabaseExtensionsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [SqlRow]
    private sealed partial record SampleRow(int Id, string Label, [SqlColumn("extra_note")] string? Note, int? Rank);

    [Fact]
    public void SqlQueryHelpersComposeInWhereInWhereAndSetAndTypedParameters()
    {
        var pg = new PostgresDatabaseDriver();
        Assert.Equal("($1, $2, $3)", SqlQuery.In([10, 20, 30]).Render(pg).Sql);
        Assert.Throws<ArgumentException>(() => SqlQuery.In(Array.Empty<int>()));

        Assert.Equal("\"id\" in ($1, $2)", SqlQuery.WhereIn(SqlQuery.Identifier("id"), [1, 2]).Render(pg).Sql);
        Assert.Equal("1 = 0", SqlQuery.WhereIn(SqlQuery.Identifier("id"), Array.Empty<int>()).Render(pg).Sql);
        Assert.Throws<ArgumentException>(() => SqlQuery.WhereIn(SqlQuery.Empty, [1]));

        var where = SqlQuery.WhereAnd([SqlQuery.Empty, SqlQuery.From($"a = {1}"), SqlQuery.From($"b = {2}")]);
        Assert.Equal("a = $1 and b = $2", where.Render(pg).Sql);
        var set = SqlQuery.Set([SqlQuery.From($"name = {"alice"}"), SqlQuery.From($"meta = {SqlQuery.Jsonb("{\"k\":1}")}")]);
        var (setSql, setParams) = set.Render(pg);
        Assert.Equal("name = $1, meta = $2", setSql);
        Assert.Equal("jsonb", Assert.IsType<SqlParameter>(setParams[1]).DataTypeName);

        var npgsqlParam = new NpgsqlParameter();
        pg.BindParameter(npgsqlParam, 0, new SqlParameter("{\"ok\":true}", DbType.String, "jsonb"));
        Assert.Equal("{\"ok\":true}", npgsqlParam.Value);
        Assert.Equal("jsonb", npgsqlParam.DataTypeName);

        Assert.Throws<ArgumentException>(() => new SqlColumnAttribute(" "));
        Assert.Equal("custom", new SqlColumnAttribute("custom").Name);
    }

    [Fact]
    public void DbDataReaderExtensionsHandleTypedNullableAndNamedReads()
    {
        using var reader = new NamedFakeReader(
            ["id", "label", "extra_note", "rank"],
            [[1, "alpha", DBNull.Value, DBNull.Value], [2, "beta", "memo", 5]]);

        Assert.True(reader.Read());
        Assert.Equal(1, reader.Get<int>(0));
        Assert.Equal("alpha", reader.Get<string>("label"));
        Assert.Null(reader.GetOrNull<string>(2));
        Assert.Null(reader.GetOrNull<string>("extra_note"));
        Assert.Null(reader.GetNullable<int>(3));
        Assert.Null(reader.GetNullable<int>("rank"));
        Assert.Equal(new SampleRow(1, "alpha", null, null), SampleRow.Read(reader));

        Assert.True(reader.Read());
        Assert.Equal("memo", reader.GetOrNull<string>("extra_note"));
        Assert.Equal(5, reader.GetNullable<int>("rank"));
        Assert.Equal(new SampleRow(2, "beta", "memo", 5), SampleRow.Read(reader));
        Assert.Equal(4, SampleRow.Columns.Count);
        Assert.Equal("extra_note", SampleRow.Columns[2].Name);
        Assert.True(SampleRow.Columns[2].AllowNull);
        Assert.True(SampleRow.Columns[3].AllowNull);
        Assert.False(SampleRow.Columns[0].AllowNull);
    }

    [Fact]
    public async Task ConnectionSupportsOnWriteQueryVariantsMultipleResultSetsAndFileQueries()
    {
        var temp = Directory.CreateTempSubdirectory("db ext ");
        try
        {
            var queries = temp.CreateSubdirectory(Path.Combine("queries", "pgsql"));
            await File.WriteAllTextAsync(Path.Combine(queries.FullName, "items.sql"), "select id, label, extra_note, rank from items;", Token);

            var writeSource = new FakeDbDataSource("write")
            {
                ReaderProvider = _ => new NamedFakeReader(
                    ["id", "label", "extra_note", "rank"],
                    [[1, "w1", "note", 7]],
                    new NamedFakeReader(["total"], [[42L]])),
            };
            await using var writeLifetime = writeSource.ConfigureAwait(true);
            var readSource = new FakeDbDataSource("read")
            {
                ReaderProvider = _ => new NamedFakeReader(
                    ["id", "label", "extra_note", "rank"],
                    [[2, "r1", DBNull.Value, DBNull.Value], [3, "r2", DBNull.Value, DBNull.Value]]),
            };
            await using var readLifetime = readSource.ConfigureAwait(true);
            IDatabaseConnection db = new DatabaseConnection("default", new PostgresDatabaseDriver(), writeSource, readSource, sticky: true, directory: temp.FullName, ownsSources: false);
            await using var dbLifetime = db.ConfigureAwait(true);

            Assert.True(await db.ExistsAsync($"select 1", Token));
            Assert.Equal(2, (await db.QueryFirstAsync<SampleRow>($"select * from items", Token)).Id);
            Assert.Equal(2, (await db.QueryFirstAsync(SqlQuery.Raw("select * from items"), SampleRow.Read, Token)).Id);
            Assert.Equal(2, (await db.QueryFirstOrDefaultAsync<SampleRow>(SqlQuery.Raw("select * from items"), Token))!.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.QuerySingleOrDefaultAsync<SampleRow>($"select * from items", Token));
            Assert.Equal(5, readSource.CreatedConnections);
            Assert.Equal(0, writeSource.CreatedConnections);

            var onWrite = db.OnWrite();
            Assert.Same(onWrite, onWrite.OnWrite());
            Assert.Equal(1, (await onWrite.QuerySingleOrDefaultAsync<SampleRow>(SqlQuery.Raw("insert into items returning *"), Token))!.Id);
            Assert.Equal(1, writeSource.CreatedConnections);
            Assert.Equal(1, (await db.QuerySingleAsync<SampleRow>($"select * from items", Token)).Id);
            Assert.Equal(2, writeSource.CreatedConnections);
            await onWrite.DisposeAsync();

            var (rows, total, extra) = await onWrite.QueryMultipleAsync([SqlQuery.Raw("select * from items"), SqlQuery.Raw("select count(*)")], async (grid, ct) =>
            {
                var items = await grid.ReadAsync<SampleRow>(ct).ConfigureAwait(true);
                var count = await grid.ReadScalarAsync<long>(ct).ConfigureAwait(true);
                var exhausted = await grid.ReadAsync<SampleRow>(ct).ConfigureAwait(true);
                Assert.Null(await grid.ReadFirstOrDefaultAsync<SampleRow>(ct).ConfigureAwait(true));
                Assert.Equal(0L, await grid.ReadScalarAsync<long>(ct).ConfigureAwait(true));
                await Assert.ThrowsAsync<InvalidOperationException>(() => grid.ReadSingleAsync<SampleRow>(ct)).ConfigureAwait(true);
                return (items, count, exhausted);
            }, Token);
            Assert.Single(rows);
            Assert.Equal(42L, total);
            Assert.Empty(extra);
            await Assert.ThrowsAsync<ArgumentException>(() => onWrite.QueryMultipleAsync(Array.Empty<SqlQuery>(), (_, _) => Task.FromResult(0), Token));

            Assert.Equal(1, await onWrite.ScalarFileAsync<int>("items", cancellationToken: Token));
            Assert.Single(await onWrite.QueryFileAsync<SampleRow>("items", cancellationToken: Token));
            Assert.Equal(1, (await onWrite.QueryFileFirstOrDefaultAsync<SampleRow>("items", cancellationToken: Token))!.Id);
            Assert.Equal(1, (await onWrite.QueryFileSingleAsync<SampleRow>("items", cancellationToken: Token)).Id);
            await AssertSingleStreamAsync(onWrite.StreamFileAsync<SampleRow>("items", cancellationToken: Token));
            await AssertSingleStreamAsync(onWrite.StreamAsync<SampleRow>($"select * from items", Token));
            await AssertSingleStreamAsync(onWrite.StreamAsync<SampleRow>(SqlQuery.Raw("select * from items"), Token));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public async Task EmptyResultQueriesAndGridReaderSingleHandleBoundaryCases()
    {
        var emptySource = new FakeDbDataSource("empty") { ReaderProvider = _ => new NamedFakeReader(["id"], []) };
        await using var emptyLifetime = emptySource.ConfigureAwait(true);
        IDatabaseConnection db = new DatabaseConnection("empty", new PostgresDatabaseDriver(), emptySource, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);
        Assert.False(await db.ExistsAsync($"select 1", Token));
        Assert.Null(await db.QuerySingleOrDefaultAsync<SampleRow>($"select 1", Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.QueryFirstAsync<SampleRow>($"select 1", Token));

        var gridSource = new FakeDbDataSource("grid")
        {
            ReaderProvider = _ => new NamedFakeReader(
                ["id", "label", "extra_note", "rank"],
                [[9, "only", DBNull.Value, DBNull.Value]],
                new NamedFakeReader(["id", "label", "extra_note", "rank"], [[10, "second", DBNull.Value, DBNull.Value]])),
        };
        await using var gridLifetime = gridSource.ConfigureAwait(true);
        var gridDb = new DatabaseConnection("grid", new PostgresDatabaseDriver(), gridSource, ownsSources: false);
        await using var gridDbLifetime = gridDb.ConfigureAwait(true);
        var (first, second) = await gridDb.QueryMultipleAsync(SqlQuery.Raw("select 1; select 2;"), async (grid, ct) =>
            (await grid.ReadFirstOrDefaultAsync<SampleRow>(ct).ConfigureAwait(true), await grid.ReadSingleAsync<SampleRow>(ct).ConfigureAwait(true)), Token);
        Assert.Equal(9, first!.Id);
        Assert.Equal(10, second.Id);
    }

    [Fact]
    public async Task ProhibitsDestructiveCommandsHandlesMissingMigrationsFolderAndForwardsCliFlags()
    {
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() };
        var manager = new DatabaseManager(drivers, DatabaseConnectionOptions.FromConnectionString("default", "pgsql", "Host=localhost"));
        await using var managerLifetime = manager.ConfigureAwait(true);
        Assert.False(manager.DestructiveCommandsProhibited);
        manager.ProhibitDestructiveCommands();
        Assert.True(manager.DestructiveCommandsProhibited);
        manager.ProhibitDestructiveCommands(false);
        Assert.False(manager.DestructiveCommandsProhibited);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MigrationCommand.RunAsync(["migrate:fresh", "--force"], "Host=localhost", "local", null,
                new MigrationOptions(ProhibitDestructive: true), null, null, Token));

        var temp = Directory.CreateTempSubdirectory("missing mig ");
        try
        {
            var fakeSource = new FakeDbDataSource("mig");
            await using var fakeLifetime = fakeSource.ConfigureAwait(true);
            var fakeDriver = new FakeDbDataSource.FakeDriver((_, _) => fakeSource, new EmptyDialect());
            var conn = new DatabaseConnection("test", fakeDriver, fakeSource, directory: temp.FullName, ownsSources: false);
            await using var connLifetime = conn.ConfigureAwait(true);
            var runner = new MigrationRunner(conn, temp.FullName);
            Assert.Equal("", await runner.StatusAsync(Token));
            Assert.Equal("Nothing to migrate.", await runner.MigrateAsync(new MigrationOptions(Pretend: true), Token));

            Directory.CreateDirectory(Path.Combine(temp.FullName, "database", "migrations", "pgsql"));
            var line = CommandRegistry.Create(temp.FullName);
            RuntimeCommands.Register(line, Application.Configure(), temp.FullName);
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, await line.RunAsync(["make:migration", "create_widgets", "--down"], output, error));
            var createdFile = Path.Combine(temp.FullName, "database", "migrations", "pgsql", output.ToString().Trim());
            Assert.Contains("-- +migrate Down", await File.ReadAllTextAsync(createdFile, Token), StringComparison.Ordinal);

            var migrateCmd = new MigrateRefreshCommand(temp.FullName);
            var parsedArgs = new Arguments();
            parsedArgs.Add("pretend", "true");
            parsedArgs.Add("force", "true");
            parsedArgs.Add("seed", "true");
            parsedArgs.Add("class", "DemoSeeder");
            Assert.Equal(["migrate:refresh", "--pretend", "--force", "--seed", "--class=DemoSeeder"], migrateCmd.BuildArgs(parsedArgs));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public async Task NestedTransactionsRejectOptionOverridesAndRetriesUseClock()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var attempts = 0;
        var run = DatabaseTransaction.RunForTestWithRetriesAsync(
            () => new DatabaseTransaction.Hooks(() => false, _ => Task.CompletedTask, _ => Task.CompletedTask, () => Task.CompletedTask,
                (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask),
            _ =>
            {
                attempts++;
                if (attempts == 1)
                    throw new IOException("deadlock");
                return Task.CompletedTask;
            },
            new TransactionOptions(Attempts: 2, RetryDelay: TimeSpan.FromSeconds(5), Time: clock),
            ex => ex is IOException,
            Token);
        clock.Advance(TimeSpan.FromSeconds(5));
        await run.ConfigureAwait(true);
        Assert.Equal(2, attempts);

        var source = new FakeDbDataSource("tx");
        await using var sourceLifetime = source.ConfigureAwait(true);
        await DatabaseTransaction.RunAsync(source, async _ =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DatabaseTransaction.RunAsync(source, _ => Task.CompletedTask, new TransactionOptions(IsolationLevel.Serializable), null, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DatabaseTransaction.RunAsync(source, _ => Task.CompletedTask, new TransactionOptions(Attempts: 2), null, Token)).ConfigureAwait(true);
        }, Token);
    }

    private static async Task AssertSingleStreamAsync(IAsyncEnumerable<SampleRow> stream)
    {
        var list = new List<SampleRow>();
        await foreach (var item in stream.ConfigureAwait(true))
            list.Add(item);
        Assert.Single(list);
    }

    private sealed class EmptyDialect : IDatabaseMigrationDialect
    {
        public Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default) => work(cancellationToken);
        public Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AppliedMigration>>([]);
        public Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NamedFakeReader(string[] columns, object[][] rows, NamedFakeReader? next = null) : DbDataReader
    {
        private readonly string[] cols = columns;
        private readonly object[][] data = rows;
        private readonly NamedFakeReader? nextReader = next;
        private NamedFakeReader? active;
        private int index = -1;

        private NamedFakeReader Current => active ?? this;
        public override int FieldCount => Current.cols.Length;
        public override bool HasRows => Current.data.Length > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => 0;
        public override int Depth => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read() => ++index < Current.data.Length;
        public override bool NextResult()
        {
            if (Current.nextReader is null)
                return false;
            active = Current.nextReader;
            index = -1;
            return true;
        }
        public override int GetOrdinal(string name) => Array.FindIndex(Current.cols, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
        public override string GetName(int ordinal) => Current.cols[ordinal];
        public override object GetValue(int ordinal) => Current.data[index][ordinal];
        public override bool IsDBNull(int ordinal) => GetValue(ordinal) is null or DBNull;
        public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal);
        public override byte GetByte(int ordinal) => (byte)GetValue(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => (char)GetValue(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override DateTime GetDateTime(int ordinal) => (DateTime)GetValue(ordinal);
        public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal);
        public override double GetDouble(int ordinal) => (double)GetValue(ordinal);
        public override Type GetFieldType(int ordinal) => typeof(object);
        public override float GetFloat(int ordinal) => (float)GetValue(ordinal);
        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal);
        public override short GetInt16(int ordinal) => (short)GetValue(ordinal);
        public override int GetInt32(int ordinal) => (int)GetValue(ordinal);
        public override long GetInt64(int ordinal) => (long)GetValue(ordinal);
        public override string GetString(int ordinal) => (string)GetValue(ordinal);
        public override int GetValues(object[] values) => 0;
        public override IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                nextReader?.Dispose();
            base.Dispose(disposing);
        }
    }
}
