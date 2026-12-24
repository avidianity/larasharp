using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class PostgresDateTimeOffsetTests
{
    private static readonly DateTimeOffset Manila = new(2026, 12, 25, 7, 30, 0, TimeSpan.FromHours(8));

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task ValuesWithAnOffsetKeepTheirInstant() =>
        RunAsync(static async (db, ct) =>
        {
            Assert.Equal(Manila, await db.ScalarAsync<DateTimeOffset>($"select {Manila}::timestamptz", ct).ConfigureAwait(false));
            Assert.Equal(Manila, await db.ScalarAsync<DateTimeOffset>($"select {new SqlParameter(Manila, DataTypeName: "timestamptz")}", ct).ConfigureAwait(false));
            Assert.Null(await db.ScalarAsync<DateTimeOffset?>($"select null::timestamptz", ct).ConfigureAwait(false));
            Assert.Equal(new DateOnly(2026, 12, 25), await db.ScalarAsync<DateOnly>($"select date '2026-12-25'", ct).ConfigureAwait(false));
            Assert.Equal(new TimeOnly(7, 30), await db.ScalarAsync<TimeOnly>($"select time '07:30'", ct).ConfigureAwait(false));

            DateTimeOffset[] array = [Manila, Manila.AddDays(1)];
            List<DateTimeOffset?> withNull = [Manila, null];
            Assert.True(await db.ScalarAsync<bool>($"select {Manila.ToUniversalTime()} = any({array})", ct).ConfigureAwait(false));
            Assert.Equal(2, await db.ScalarAsync<int>($"select array_position({withNull}, null)", ct).ConfigureAwait(false));
        });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    [InlineData("timetz")]
    [InlineData("time with time zone")]
    public Task TimeWithTimeZoneKeepsItsOffset(string type) =>
        RunAsync(async (db, ct) =>
        {
            Assert.Equal("07:30:00+08", await db.ScalarAsync<string>($"select {new SqlParameter(Manila, DataTypeName: type)}::text", ct).ConfigureAwait(false));
        });

    private static Task RunAsync(Func<IDatabaseConnection, CancellationToken, Task> verify)
    {
        var ct = TestContext.Current.CancellationToken;
        return TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
        {
            var manager = new DatabaseManager(
                new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() },
                DatabaseConnectionOptions.FromConnectionString("default", "pgsql", database),
                AppContext.BaseDirectory);
            await using var lifetime = manager.ConfigureAwait(false);
            var db = manager.Connection();
            await verify(db, ct).ConfigureAwait(false);
        }, ct);
    }
}
