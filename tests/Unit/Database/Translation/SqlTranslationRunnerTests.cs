using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Targets;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlTranslationRunnerTests
{
    [Fact]
    public async Task WritesIsIdempotentAndCheckDetectsMissingStaleAndOrphanedFiles()
    {
        using var dir = new TempDir();
        WriteSource(dir.Path, "migrations", "20260101000001_items.sql",
            "-- +migrate Up\ncreate table items (id bigint primary key, name text not null);\n-- +migrate Down\ndrop table items;\n");
        WriteSource(dir.Path, "queries", "seed.sql",
            "insert into items (id, name) values (1, 'alpha');\n");

        var (checkMissingCode, checkMissingOut, _) = await RunAsync(dir.Path, ["--to=sqlite", "--check"]);
        Assert.Equal(1, checkMissingCode);
        Assert.Contains("Missing:", checkMissingOut, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir.Path, "database/migrations/sqlite/20260101000001_items.sql")));

        var (writeCode, writeOut, _) = await RunAsync(dir.Path, ["--to=sqlite"]);
        Assert.Equal(0, writeCode);
        Assert.Contains("Created:", writeOut, StringComparison.Ordinal);

        var targetMigration = Path.Combine(dir.Path, "database/migrations/sqlite/20260101000001_items.sql");
        var firstWriteTime = File.GetLastWriteTimeUtc(targetMigration);

        var (secondCode, secondOut, _) = await RunAsync(dir.Path, []);
        Assert.Equal(0, secondCode);
        Assert.Contains("Unchanged:", secondOut, StringComparison.Ordinal);
        Assert.Equal(firstWriteTime, File.GetLastWriteTimeUtc(targetMigration));

        var (checkOkCode, checkOkOut, _) = await RunAsync(dir.Path, ["--check"]);
        Assert.Equal(0, checkOkCode);
        Assert.Contains("up to date", checkOkOut, StringComparison.Ordinal);

        WriteSource(dir.Path, "queries", "seed.sql",
            "insert into items (id, name) values (1, 'beta');\n");
        var (checkStaleCode, checkStaleOut, _) = await RunAsync(dir.Path, ["--check"]);
        Assert.Equal(1, checkStaleCode);
        Assert.Contains("Out of date:", checkStaleOut, StringComparison.Ordinal);

        var (updateCode, updateOut, _) = await RunAsync(dir.Path, []);
        Assert.Equal(0, updateCode);
        Assert.Contains("Updated:", updateOut, StringComparison.Ordinal);

        var (badFromCode, _, badFromErr) = await RunAsync(dir.Path, ["--from=mysql", "--to=sqlite"]);
        Assert.Equal(1, badFromCode);
        Assert.Contains("Unsupported source dialect", badFromErr, StringComparison.Ordinal);

        var (badArgCode, _, badArgErr) = await RunAsync(dir.Path, ["--bogus"]);
        Assert.Equal(1, badArgCode);
        Assert.Contains("Unknown option", badArgErr, StringComparison.Ordinal);

        File.Delete(Path.Combine(dir.Path, "database/queries/pgsql/seed.sql"));
        var (checkOrphanCode, checkOrphanOut, _) = await RunAsync(dir.Path, ["--check"]);
        Assert.Equal(1, checkOrphanCode);
        Assert.Contains("Orphaned:", checkOrphanOut, StringComparison.Ordinal);

        var (cleanCode, cleanOut, _) = await RunAsync(dir.Path, []);
        Assert.Equal(0, cleanCode);
        Assert.Contains("Deleted:", cleanOut, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir.Path, "database/queries/sqlite/seed.sql")));
    }

    [Fact]
    public async Task PreservesHandwrittenAndEditedFilesAndReportsWhenSourceChanged()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        WriteSource(dir.Path, "migrations", "20260101000000_custom.sql",
            "create function f() returns int language plpgsql as $$ begin return 1; end; $$;");
        var handwrittenMigration = Path.Combine(dir.Path, "database/migrations/sqlite/20260101000000_custom.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(handwrittenMigration)!);
        await File.WriteAllTextAsync(handwrittenMigration, "-- Handwritten SQLite migration\ncreate table custom (id integer primary key);\n", ct);

        WriteSource(dir.Path, "queries", "find.sql", "select 1;\n");

        var (firstCode, _, firstErr) = await RunAsync(dir.Path, []);
        Assert.Equal(0, firstCode);
        Assert.Contains("Handwritten (preserved):", firstErr, StringComparison.Ordinal);

        var generatedQuery = Path.Combine(dir.Path, "database/queries/sqlite/find.sql");
        var originalContent = await File.ReadAllTextAsync(generatedQuery, ct);
        var editedContent = originalContent + "-- developer customization\n";
        await File.WriteAllTextAsync(generatedQuery, editedContent, ct);

        WriteSource(dir.Path, "queries", "find.sql", "select 2;\n");

        var (secondCode, _, secondErr) = await RunAsync(dir.Path, []);
        Assert.Equal(0, secondCode);
        Assert.Contains("source changed since generation", secondErr, StringComparison.Ordinal);
        Assert.Equal(editedContent, await File.ReadAllTextAsync(generatedQuery, ct));
        Assert.Contains("Handwritten SQLite migration", await File.ReadAllTextAsync(handwrittenMigration, ct), StringComparison.Ordinal);

        File.Delete(Path.Combine(dir.Path, "database/queries/pgsql/find.sql"));
        var (afterDeleteCode, _, _) = await RunAsync(dir.Path, []);
        Assert.Equal(0, afterDeleteCode);
        Assert.True(File.Exists(generatedQuery));
    }

    [Fact]
    public async Task TwoTargetsParseOnceAndFailAllOrNothing()
    {
        using var dir = new TempDir();
        WriteSource(dir.Path, "migrations", "20260101000001_items.sql",
            "create table items (id bigint primary key);\n");
        WriteSource(dir.Path, "queries", "get_one.sql", "select 1;\n");

        var mysqlSuccess = new FakeMysqlTranslationTarget();
        var (okCode, _, _) = await RunAsync(dir.Path, ["--to=sqlite,mysql"], extraTargets: [mysqlSuccess]);
        Assert.Equal(0, okCode);
        Assert.Equal(2, mysqlSuccess.ReceivedFiles.Count);
        Assert.True(File.Exists(Path.Combine(dir.Path, "database/migrations/sqlite/20260101000001_items.sql")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "database/migrations/mysql/20260101000001_items.sql")));

        using var dir2 = new TempDir();
        WriteSource(dir2.Path, "migrations", "20260101000001_items.sql",
            "create table items (id bigint primary key);\ndrop table items;\n");
        var mysqlFail = new FakeMysqlTranslationTarget(failOnDrop: true);

        var (failCode, _, failErr) = await RunAsync(dir2.Path, ["--to=sqlite,mysql"], extraTargets: [mysqlFail]);
        Assert.Equal(1, failCode);
        Assert.Contains("No files were written", failErr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir2.Path, "database/migrations/sqlite/20260101000001_items.sql")));
        Assert.False(File.Exists(Path.Combine(dir2.Path, "database/migrations/mysql/20260101000001_items.sql")));
    }

    [Fact]
    public async Task HandlesCrLfUtf8BomAndMissingTargetGuidance()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        var sourcePath = Path.Combine(dir.Path, "database/queries/pgsql/hello.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        await File.WriteAllBytesAsync(sourcePath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            .GetBytes("select 1 as one,\r\n  'ok' as status;\r\n"), ct);

        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        var noTargetCode = await SqlTranslation.RunAsync(["--base-path=" + dir.Path], static _ => { }, outWriter, errWriter);
        Assert.Equal(1, noTargetCode);
        Assert.Contains("AddTarget", errWriter.ToString(), StringComparison.Ordinal);

        var (okCode, _, _) = await RunAsync(dir.Path, ["--base-path=" + dir.Path]);
        Assert.Equal(0, okCode);
        var generatedBytes = await File.ReadAllBytesAsync(Path.Combine(dir.Path, "database/queries/sqlite/hello.sql"), ct);
        Assert.False(generatedBytes.Length >= 3 && generatedBytes[0] == 0xEF && generatedBytes[1] == 0xBB && generatedBytes[2] == 0xBF);
        var text = Encoding.UTF8.GetString(generatedBytes);
        Assert.DoesNotContain("\r\n", text, StringComparison.Ordinal);
        Assert.Contains("SELECT 1 AS \"one\", 'ok' AS \"status\";", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EndToEndTranslatesMigratesSeedsAndReadsOnRealSqlite()
    {
        using var dir = new TempDir();
        WriteSource(dir.Path, "migrations", "20260101000001_create_books.sql", """
            -- +migrate Up
            create table books (
                id bigint generated always as identity primary key,
                title text collate "C" not null,
                published boolean not null default false,
                created_at timestamptz not null default now()
            );
            -- +migrate Down
            drop table if exists books;
            """);
        WriteSource(dir.Path, "migrations", "20260101000002_require_isbn.sql", """
            -- +migrate Up
            alter table books add column isbn text;
            alter table books alter column isbn set not null;
            -- +migrate Down
            alter table books drop column isbn;
            """);
        WriteSource(dir.Path, "queries", "seed.sql", """
            insert into books (title, published, isbn)
            values ('The Pragmatic Programmer', true, '978-0135957059'),
                   ('Draft Notes', false, '978-0000000000');
            """);
        WriteSource(dir.Path, "queries", "published_books.sql", """
            select title from books where published is true and title like 'The %' order by title asc;
            """);

        var (translateCode, translateOut, translateErr) = await RunAsync(dir.Path, []);
        Assert.True(translateCode == 0, translateOut + translateErr);
        Assert.Contains("SQL translation complete", translateOut, StringComparison.Ordinal);

        var dbFile = Path.Combine(dir.Path, "app.sqlite");
        var driver = new SqliteDatabaseDriver();
        var connOptions = DatabaseConnectionOptions.FromConnectionString("default", "sqlite", $"Data Source={dbFile}");

        var dbDir = Path.Combine(dir.Path, "database");
        var migrateOutput = await MigrationCommand.RunAsync(
            ["migrate:fresh", "--seed"],
            connOptions,
            driver,
            environment: "testing",
            directory: dbDir,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("20260101000001_create_books.sql", migrateOutput, StringComparison.Ordinal);
        Assert.Contains("20260101000002_require_isbn.sql", migrateOutput, StringComparison.Ordinal);

        var source = driver.CreateDataSource(connOptions);
        await using (source)
        {
            var connection = new DatabaseConnection("default", driver, source, directory: dbDir);
            await using (connection)
            {
                var titles = await connection.QueryFileAsync(
                    "published_books",
                    static r => r.GetString(0),
                    cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(["The Pragmatic Programmer"], titles);
            }
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        string rootPath,
        string[] args,
        ISqlTranslationTarget[]? extraTargets = null)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await SqlTranslation.RunAsync(args, options =>
        {
            options.BasePath = rootPath;
            options.AddTarget(new SqliteTranslationTarget());
            if (extraTargets is not null)
            {
                foreach (var extra in extraTargets)
                    options.AddTarget(extra);
            }
        }, stdout, stderr).ConfigureAwait(false);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static void WriteSource(string root, string kind, string fileName, string content)
    {
        var path = Path.Combine(root, "database", kind, "pgsql", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "larasharp-sql-translate-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
