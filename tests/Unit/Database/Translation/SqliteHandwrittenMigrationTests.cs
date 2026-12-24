using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks that a later table rebuild cannot undo what a handwritten SQLite migration did.</summary>
public sealed class SqliteHandwrittenMigrationTests
{
    private const string Schema = """
        create table a (id int primary key, n int);
        create table b (id int primary key, k int, a_id int references a);
        create index b_k on b (k);
        create table log (id int primary key, note text);
        create view v as select id, k from b;
        """;

    private const string Rebuild = "drop view if exists v; alter table b alter column k set not null;";

    [Theory]
    [InlineData("DROP INDEX b_k;", "drop index b_k;")]
    [InlineData("CREATE TRIGGER tg AFTER INSERT ON b BEGIN INSERT INTO log (id) VALUES (new.id); END;", "alter table log add column extra text;")]
    [InlineData("DROP INDEX \"b_k\";", null)]
    [InlineData("DROP INDEX [B_K];", null)]
    [InlineData("DROP INDEX main.`b_k`;", null)]
    [InlineData("DROP INDEX 'b_k';", null)]
    [InlineData("REINDEX b_k;", null)]
    [InlineData("ALTER TABLE b ADD COLUMN extra TEXT DEFAULT 'keep me';", null)]
    [InlineData("ALTER TABLE a RENAME COLUMN id TO key;", null)]
    [InlineData("CREATE TRIGGER tg AFTER INSERT ON b BEGIN INSERT INTO log (id) VALUES (new.id); END;", null)]
    [InlineData("CREATE TRIGGER tg AFTER INSERT ON log BEGIN UPDATE b SET k = 1; END;", null)]
    [InlineData("CREATE VIEW w AS SELECT id FROM b;", null)]
    [InlineData("DROP VIEW v; CREATE VIEW v AS SELECT 1 AS id, 2 AS k;", null)]
    [InlineData("CREATE UNIQUE INDEX b_extra ON b (k) WHERE k > 1; -- it's a comment\n/* and 'another */", null)]
    public async Task ARebuildIsRefusedForEachTableThatAHandwrittenFileNames(string handwritten, string? source)
    {
        using var project = await Project.CreateAsync(handwritten, source);

        Assert.Contains("has unknown schema", await project.TranslateOrMigrateAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DROP INDEX somewhere_else;", "DROP 'somewhere_else'")]
    [InlineData("DROP TRIGGER IF EXISTS somewhere_else;", "DROP 'somewhere_else'")]
    [InlineData("CREATE TABLE z (id INT, note TEXT DEFAULT 'open);", "not closed")]
    [InlineData("CREATE TABLE z (id INT); /* open", "not closed")]
    [InlineData("CREATE TABLE \"z (id INT);", "not closed")]
    [InlineData("PRAGMA writable_schema = ON;", "'PRAGMA writable_schema'")]
    [InlineData("ATTACH 'x.db' AS x;", "'ATTACH'")]
    [InlineData("(1);", "'('")]
    public async Task EveryLaterRebuildIsRefusedAfterAHandwrittenFileThatIsNotUnderstood(string handwritten, string expected)
    {
        using var project = await Project.CreateAsync(handwritten, source: null);

        var result = await project.TranslateOrMigrateAsync();

        Assert.Contains("database/migrations/sqlite/20260101000002_change.sql", result, StringComparison.Ordinal);
        Assert.Contains(expected, result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE TRIGGER tg AFTER INSERT ON log BEGIN DELETE FROM log WHERE id < 0; END;")]
    [InlineData("CREATE TRIGGER tg AFTER INSERT ON log BEGIN SELECT 1; END; DROP TRIGGER tg; CREATE INDEX log_note ON log (note); DROP INDEX log_note;")]
    [InlineData("-- +migrate WithoutForeignKeys\nPRAGMA foreign_key_check; CREATE TABLE z (id INT); INSERT INTO z VALUES (1);")]
    public async Task ARebuildOfATableThatNoHandwrittenFileNamesStillWorks(string handwritten)
    {
        using var project = await Project.CreateAsync(handwritten, source: null);

        var result = await project.TranslateOrMigrateAsync();

        Assert.Contains("\"k\" INTEGER NOT NULL", result, StringComparison.Ordinal);
        Assert.Contains("CREATE INDEX \"b_k\"", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE TRIGGER tg INSTEAD OF INSERT ON v BEGIN INSERT INTO log (id) VALUES (new.id); END;", "create or replace view v as select id from b;", false)]
    [InlineData("ATTACH 'x.db' AS x;", "create or replace view v as select id from b;", false)]
    [InlineData("CREATE TRIGGER tg INSTEAD OF INSERT ON v BEGIN INSERT INTO log (id) VALUES (new.id); END;", "drop view v; create view v as select id from b; create or replace view v as select k from b;", true)]
    [InlineData("INSERT INTO log (id) VALUES (1);", "create or replace view v as select id from b;", true)]
    public async Task ReplacingAViewIsRefusedWhenItWouldDropAHandwrittenTrigger(string handwritten, string later, bool allowed)
    {
        using var project = await Project.CreateAsync(handwritten, source: null);
        project.WriteSource("20260101000003_rebuild.sql", later);

        var result = await project.TranslateOrMigrateAsync();

        Assert.Equal(allowed, !result.Contains("CREATE OR REPLACE VIEW v", StringComparison.Ordinal));
        Assert.Equal(allowed, result.Contains("CREATE VIEW \"v\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUnmodifiedGeneratedFileWithoutASourceIsNotHandwritten()
    {
        using var project = await Project.CreateAsync("DROP INDEX b_k;", "drop index b_k;");
        project.DeleteHandwritten();
        project.WriteSource("20260101000003_rebuild.sql", "drop view v;");
        Assert.Contains("CREATE TABLE \"b\"", await project.TranslateOrMigrateAsync(), StringComparison.Ordinal);

        project.DeleteSource("20260101000002_change.sql");
        project.WriteSource("20260101000003_rebuild.sql", Rebuild);

        Assert.Null(project.Translate());
    }

    [Theory]
    [InlineData("drop index b_k;")]
    [InlineData("drop view v;")]
    [InlineData("drop trigger tg on b;")]
    [InlineData("alter index b_k rename to b_k2;")]
    public void ASkippedStatementMarksTheTableThatOwnsTheObject(string skipped)
    {
        var outputs = new SqliteTranslationTarget().TranslateAll(
        [
            SqliteTranslationTargetTests.Parse("20260101000001_schema.sql", SqlFileKind.Migration, Schema),
            SqliteTranslationTargetTests.Parse("20260101000002_skip.sql", SqlFileKind.Migration, "-- +translate skip sqlite: not needed\n" + skipped),
            SqliteTranslationTargetTests.Parse("20260101000003_rebuild.sql", SqlFileKind.Migration, Rebuild),
        ]);

        Assert.Contains("has unknown schema", Assert.Single(outputs[2].Diagnostics).Reason, StringComparison.Ordinal);
    }

    /// <summary>A project folder with one PostgreSQL schema, one handwritten SQLite file and a later rebuild of table <c>b</c>.</summary>
    private sealed class Project : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        private string PostgresFolder => Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        private string SqliteFolder => Path.Combine(workspace.Root, "database", "migrations", "sqlite");

        internal static async Task<Project> CreateAsync(string handwritten, string? source)
        {
            var project = new Project();
            Directory.CreateDirectory(project.PostgresFolder);
            Directory.CreateDirectory(project.SqliteFolder);
            project.WriteSource("20260101000001_schema.sql", Schema);
            project.WriteSource("20260101000003_rebuild.sql", Rebuild);
            if (source is not null)
                project.WriteSource("20260101000002_change.sql", source);
            await File.WriteAllTextAsync(
                Path.Combine(project.SqliteFolder, "20260101000002_change.sql"), handwritten, TestContext.Current.CancellationToken).ConfigureAwait(false);
            return project;
        }

        internal void WriteSource(string name, string sql) => File.WriteAllText(Path.Combine(PostgresFolder, name), sql);

        internal void DeleteSource(string name) => File.Delete(Path.Combine(PostgresFolder, name));

        internal void DeleteHandwritten() => File.Delete(Path.Combine(SqliteFolder, "20260101000002_change.sql"));

        /// <summary>Translates the project and returns the diagnostics, or <see langword="null"/> when nothing is refused.</summary>
        internal string? Translate()
        {
            var report = new SqlTranslator([new SqliteTranslationTarget()]).TranslateDirectory(workspace.Root, "pgsql", ["sqlite"]);
            return report.HasErrors ? string.Join('\n', report.Diagnostics.Select(static d => d.Format())) : null;
        }

        /// <summary>Translates the project, and runs the SQLite files with the real runner when nothing is refused. Returns the diagnostics or the final schema.</summary>
        internal async Task<string> TranslateOrMigrateAsync()
        {
            if (Translate() is { } refusal)
                return refusal;
            var ct = TestContext.Current.CancellationToken;
            var path = Path.Combine(workspace.Root, $"{Guid.NewGuid():N}.sqlite");
            await File.WriteAllBytesAsync(path, [], ct).ConfigureAwait(false);
            var driver = new SqliteDatabaseDriver();
            var folder = Path.Combine(workspace.Root, "database");
            var connection = new DatabaseConnection(
                "test", driver, driver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("test", "sqlite", $"Data Source={path}")), directory: folder);
            await using (connection.ConfigureAwait(false))
                await new MigrationRunner(connection, folder).MigrateAsync(cancellationToken: ct).ConfigureAwait(false);

            var sqlite = new SqliteConnection($"Data Source={path};Pooling=False");
            await using var lifetime = sqlite.ConfigureAwait(false);
            await sqlite.OpenAsync(ct).ConfigureAwait(false);
            using var command = sqlite.CreateCommand();
            command.CommandText = "SELECT group_concat(sql, char(10)) FROM sqlite_schema";
            return (string)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }

        public void Dispose() => workspace.Dispose();
    }
}
