using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

public sealed class PostgresLostTransactionTests
{
    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task AConnectionThatDiesInATransactionKeepsItsErrorAndRunsTheRollbackCallbacks() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var callbackRan = false;
        var db = new DatabaseConnection("default", new PostgresDatabaseDriver(), NpgsqlDataSource.Create(database), ownsSources: true);
        await using var lifetime = db.ConfigureAwait(true);

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.TransactionAsync(async transaction =>
        {
            transaction.AfterRollback(_ =>
            {
                callbackRan = true;
                return Task.CompletedTask;
            });
            await db.ExecuteAsync(SqlQuery.Raw("select pg_terminate_backend(pg_backend_pid())"), Token).ConfigureAwait(true);
        }, cancellationToken: Token)).ConfigureAwait(true);

        Assert.Equal(PostgresErrorCodes.AdminShutdown, error.SqlState);
        Assert.True(callbackRan);
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("select 1"), Token).ConfigureAwait(true));
    }, Token);
}
