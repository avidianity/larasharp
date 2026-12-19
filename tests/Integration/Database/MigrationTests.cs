using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class MigrationTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task ForwardBatches() => RunIsolatedAsync(VerifyAsync);

    private static Task RunIsolatedAsync(Func<string, Task> check) =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            check, TestContext.Current.CancellationToken);

    private static async Task VerifyAsync(string database)
    {
        var directory = Directory.CreateTempSubdirectory("migration tests ");
        var token = TestContext.Current.CancellationToken;
        Task<string> Run(params string[] args) =>
            MigrationCommand.RunAsync(args, database, "testing", directory.FullName, token);

        try
        {
            foreach (var folder in new[] { "queries", "migrations" })
            {
                var target = directory.CreateSubdirectory(folder);
                foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "database", folder)))
                    File.Copy(file, Path.Combine(target.FullName, Path.GetFileName(file)));
            }
            var first = await Run("migrate").ConfigureAwait(true);
            Assert.Equal(first, await Run("migrate:fresh").ConfigureAwait(true));
            await Run("db:seed").ConfigureAwait(true);
            var name = await Run("make:migration", "sample").ConfigureAwait(true);
            var filePath = Path.Combine(directory.FullName, "migrations", name);
            const string create = "create table sample(id int primary key);";
            await File.WriteAllTextAsync(filePath, create, token).ConfigureAwait(true);
            Assert.Contains(name + " pending", await Run("migrate:status").ConfigureAwait(true), StringComparison.Ordinal);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run("migrate")).ConfigureAwait(true);
            await File.WriteAllTextAsync(filePath, create + "select 1/0;", token).ConfigureAwait(true);
            await Assert.ThrowsAsync<PostgresException>(() => Run("migrate")).ConfigureAwait(true);
            await File.WriteAllTextAsync(filePath, create + """
                create trigger capture after insert or update or delete on sample
                for each row execute function history.capture();
                insert into sample values (1);
                """, token).ConfigureAwait(true);
            var second = await Run("migrate").ConfigureAwait(true);
            Assert.Contains(name + " 2", second, StringComparison.Ordinal);
            Assert.Equal(second, await Run("migrate").ConfigureAwait(true));
            await File.AppendAllTextAsync(filePath, "-- changed", token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidDataException>(() => Run("migrate")).ConfigureAwait(true);
            File.Delete(filePath);
            await Assert.ThrowsAsync<InvalidDataException>(() => Run("migrate")).ConfigureAwait(true);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task CacheInitializationAllowsLaterMigrations() =>
        RunIsolatedAsync(VerifyCacheAsync);

    private static async Task VerifyCacheAsync(string database)
    {
        var source = NpgsqlDataSource.Create(database);
        await using var lifetime = source.ConfigureAwait(true);
        await new PostgresCache(source).InitializeAsync().ConfigureAwait(true);
        var result = await MigrationCommand.RunAsync(["migrate"], database, "testing",
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Contains("history.sql", result, StringComparison.Ordinal);
    }
}
