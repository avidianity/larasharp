using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Migrations;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Checks and runs migrations on a real database.</summary>
internal static class MigrationSteps
{
    internal const string Capture = "after insert or update or delete on {0} for each row execute function history.capture()";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static readonly string Users = $"""
        create table users (id int primary key, email text unique, name varchar(50));
        create trigger capture {Capture.Replace("{0}", "users", StringComparison.Ordinal)};
        """;

    /// <summary>Checks pending migrations after the applied migration "1", with the facts of the database.</summary>
    internal static Task<IReadOnlyList<MigrationProblem>> CheckAsync(string folder, string database, params (string Name, string Sql)[] pending) =>
        CheckAsync(folder, database, "", pending);

    /// <summary>Checks pending migrations as if the SQL <paramref name="before"/> ran in the database, which stays as it is.</summary>
    internal static async Task<IReadOnlyList<MigrationProblem>> CheckAsync(string folder, string database, string before, params (string Name, string Sql)[] pending)
    {
        Write(folder, pending);
        var users = MigrationFile.Load(PathOf(folder, "1"));
        var files = pending.Select(file => MigrationFile.Load(PathOf(folder, file.Name))).Prepend(users);
        return FindProblems(files, [new AppliedMigration(users.Name, users.Checksum, 1)], await ReadFactsAsync(database, before).ConfigureAwait(true));
    }

    internal static IReadOnlyList<MigrationProblem> FindProblems(IEnumerable<MigrationFile> files, IReadOnlyList<AppliedMigration> applied, DatabaseFacts facts) =>
        MigrationCheck.FindProblems(
            "1.0",
            ["1.0"],
            [.. files.Select(static file => new DescribedMigration(file.Name, file.Checksum, file.UpSql, file.NoTransaction))],
            RunningVersion.None,
            "one",
            new Dictionary<string, IReadOnlyList<AppliedMigration>>(StringComparer.Ordinal) { ["one"] = applied },
            facts);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL is a constant of this test.")]
    internal static async Task<DatabaseFacts> ReadFactsAsync(string database, string before = "")
    {
        using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Token).ConfigureAwait(true);
        using var transaction = await connection.BeginTransactionAsync(Token).ConfigureAwait(true);
        using var command = new NpgsqlCommand($"select 1; {before}", connection, transaction);
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        return await new CatalogReader(ControlSql.On(new PostgresDatabaseDriver(), (work, _) => work(connection, transaction))).ReadAsync(Token).ConfigureAwait(true);
    }

    /// <summary>Migrates with the default options of the runner.</summary>
    internal static Task<string> MigrateAsync(string folder, string database, params (string Name, string Sql)[] files)
    {
        Write(folder, files);
        return MigrationCommand.RunAsync(["migrate"], database, "testing", folder, options: null, Token);
    }

    /// <summary>An index needs a migration without a transaction.</summary>
    internal static string Alone(string sql) =>
        sql.Contains("concurrently", StringComparison.Ordinal) ? $"-- +migrate NoTransaction\n-- +migrate Up\n{sql}" : sql;

    /// <summary>Tests every case, also after a mistake or an exception, and then shows all cases that are wrong.</summary>
    internal static async Task AssertEachAsync<T>(IEnumerable<T> cases, Func<T, Task<string?>> findMistake)
    {
        var mistakes = new List<string>();
        foreach (var current in cases)
        {
            try
            {
                if (await findMistake(current).ConfigureAwait(true) is { } mistake)
                    mistakes.Add($"{current}\n{mistake}");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                mistakes.Add($"{current}\n{exception.GetType().Name}: {exception.Message}");
            }
        }

        Assert.True(mistakes.Count == 0, string.Join("\n\n", mistakes));
    }

    private static void Write(string folder, (string Name, string Sql)[] files)
    {
        foreach (var (name, sql) in files)
            File.WriteAllText(PathOf(folder, name), sql);
    }

    private static string PathOf(string folder, string name) => Path.Combine(folder, "migrations", "pgsql", $"2099010100000{name}_step.sql");

    /// <summary>Starts with a database and a folder that have only the migrations of the framework.</summary>
    internal static Task RunAsync(Func<string, string, Task> test) => TemplateDatabase.RunAsync(
        Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
        async database =>
        {
            using var workspace = new TempWorkspace();
            var folder = Path.Combine(workspace.Root, "database");
            Directory.CreateDirectory(Path.Combine(folder, "migrations", "pgsql"));
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql")))
                File.Copy(file, Path.Combine(folder, "migrations", "pgsql", Path.GetFileName(file)));
            await test(folder, database).ConfigureAwait(true);
        },
        Token);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL is a constant of this test.")]
    internal static async Task<string?> ExecuteAsync(string database, string sql, string actor = "old")
    {
        using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Token).ConfigureAwait(true);
        using var command = new NpgsqlCommand($"set app.actor = '{actor}'; set app.request_id = 'request'; {sql}", connection);
        return (await command.ExecuteScalarAsync(Token).ConfigureAwait(true))?.ToString();
    }
}
