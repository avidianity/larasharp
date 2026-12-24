using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed partial class PostgresUlidTests
{
    [SqlRow]
    private sealed partial record PostgresUlidRow(Ulid Id, Ulid? ParentId, string Label);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task PostgresRoundTripsUlidColumnsParametersSqlRowAndRuleChecker() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            static database => UlidDatabaseTestHelper.VerifyRoundTripAsync(
                new PostgresDatabaseDriver(),
                DatabaseConnectionOptions.FromConnectionString("default", "pgsql", database),
                "create table ulid_items (id char(26) primary key, parent_id text null, label text not null);",
                static (id, parent, label) => new PostgresUlidRow(id, parent, label),
                static (db, id) => SqlSchemaVerifier.VerifyAsync<PostgresUlidRow>(
                    db, SqlQuery.From($"select id, parent_id, label from ulid_items where id = {id}"), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);
}
