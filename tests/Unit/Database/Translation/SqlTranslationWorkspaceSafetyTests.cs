using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlTranslationWorkspaceSafetyTests
{
    [Fact]
    public void FailsWhenSourceFolderIsMissingOrContainsNoSqlFiles()
    {
        var dir = CreateTempDir("empty");
        try
        {
            var translator = new SqlTranslator([new SqliteTranslationTarget()]);
            Assert.Throws<InvalidOperationException>(() => translator.TranslateDirectory(dir, "pgsql", ["sqlite"], checkOnly: true));

            Directory.CreateDirectory(Path.Combine(dir, "database", "migrations", "pgsql"));
            Assert.Throws<InvalidOperationException>(() => translator.TranslateDirectory(dir, "pgsql", ["sqlite"], checkOnly: false));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void RefusesTargetFileDifferingOnlyByCaseFromSourceOnLinux()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var dir = CreateTempDir("case");
        Directory.CreateDirectory(Path.Combine(dir, "database", "migrations", "pgsql"));
        Directory.CreateDirectory(Path.Combine(dir, "database", "migrations", "sqlite"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "database", "migrations", "pgsql", "1_Acc.sql"),
                "create table acc (id int primary key);");
            File.WriteAllText(Path.Combine(dir, "database", "migrations", "sqlite", "1_acc.sql"),
                "-- handwritten\ncreate table acc (id int primary key);");

            var translator = new SqlTranslator([new SqliteTranslationTarget()]);
            Assert.Throws<InvalidOperationException>(() => translator.TranslateDirectory(dir, "pgsql", ["sqlite"], checkOnly: true));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task SkipFileSkipsTargetDeletesOldGeneratedFileKeepsHandwrittenAndMarksTablesUnknown()
    {
        var dir = CreateTempDir("skipfile");
        var migDir = Path.Combine(dir, "database", "migrations", "pgsql");
        Directory.CreateDirectory(migDir);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(migDir, "20260101000001_a.sql"),
                "create table a (id bigint primary key, name text);", ct);
            await File.WriteAllTextAsync(Path.Combine(migDir, "20260101000002_b.sql"),
                "create table b (id bigint primary key);", ct);

            var (initCode, _, _) = await RunSqliteToolAsync(dir, []);
            Assert.Equal(0, initCode);

            var genA = Path.Combine(dir, "database", "migrations", "sqlite", "20260101000001_a.sql");
            var genB = Path.Combine(dir, "database", "migrations", "sqlite", "20260101000002_b.sql");
            Assert.True(File.Exists(genA));
            Assert.True(File.Exists(genB));

            var (checkCode, checkOut, _) = await RunSqliteToolAsync(dir, ["--check"], o => o.SkipFile("sqlite", "20260101000001_a.sql", "Postgres only"));
            Assert.Equal(1, checkCode);
            Assert.Contains("Orphaned:", checkOut, StringComparison.Ordinal);

            var (runCode, runOut, _) = await RunSqliteToolAsync(dir, [], o => o.SkipFile("sqlite", "20260101000001_a.sql", "Postgres only"));
            Assert.Equal(0, runCode);
            Assert.Contains("Skipped:", runOut, StringComparison.Ordinal);
            Assert.Contains("Deleted:", runOut, StringComparison.Ordinal);
            Assert.False(File.Exists(genA));
            Assert.True(File.Exists(genB));

            var rebuildPath = Path.Combine(migDir, "20260101000003_rebuild_a.sql");
            await File.WriteAllTextAsync(rebuildPath, "alter table a alter column name set not null;", ct);
            var (rebuildCode, _, rebuildErr) = await RunSqliteToolAsync(dir, [], o => o.SkipFile("sqlite", "20260101000001_a.sql", "Postgres only"));
            Assert.Equal(1, rebuildCode);
            Assert.Contains("unknown schema", rebuildErr, StringComparison.OrdinalIgnoreCase);
            File.Delete(rebuildPath);

            await File.WriteAllTextAsync(genA, "-- handwritten\ncreate table a (id integer primary key);\n", ct);
            var (hwCode, _, hwErr) = await RunSqliteToolAsync(dir, [], o => o.SkipFile("sqlite", "20260101000001_a.sql", "Postgres only"));
            Assert.Equal(0, hwCode);
            Assert.True(File.Exists(genA));
            Assert.Contains("Handwritten (preserved):", hwErr, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task SkipFileNamingNonExistentFileIsAnErrorAndUnregisteredTargetWarns()
    {
        var dir = CreateTempDir("skipmissing");
        Directory.CreateDirectory(Path.Combine(dir, "database", "migrations", "pgsql"));
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(dir, "database", "migrations", "pgsql", "20260101000001_a.sql"),
                "create table a (id bigint primary key);",
                TestContext.Current.CancellationToken);

            var (code, _, stderr) = await RunSqliteToolAsync(dir, [], o => o.SkipFile("sqllite", "20260101000099_missing.sql", "stale entry"));
            Assert.Equal(1, code);
            Assert.Contains("20260101000099_missing.sql", stderr, StringComparison.Ordinal);
            Assert.Contains("Warning:", stderr, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task TwoPhaseWriteCleansUpTempFilesAndReportsClearErrorOnIoFailure()
    {
        var dir = CreateTempDir("iofail");
        var migDir = Path.Combine(dir, "database", "migrations", "pgsql");
        var targetMigDir = Path.Combine(dir, "database", "migrations", "sqlite");
        Directory.CreateDirectory(migDir);
        Directory.CreateDirectory(targetMigDir);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(migDir, "20260101000001_a.sql"), "create table a (id bigint primary key);", ct);
            await File.WriteAllTextAsync(Path.Combine(migDir, "20260101000002_b.sql"), "create table b (id bigint primary key);", ct);
            Directory.CreateDirectory(Path.Combine(targetMigDir, "20260101000002_b.sql"));

            var (code, _, errText) = await RunSqliteToolAsync(dir, []);
            Assert.Equal(1, code);
            Assert.Contains("Error:", errText, StringComparison.Ordinal);
            Assert.Contains("already replaced", errText, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(targetMigDir, "*.tmp"));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    private static async Task<(int Code, string Stdout, string Stderr)> RunSqliteToolAsync(
        string rootPath,
        string[] args,
        Action<SqlTranslationOptions>? extra = null)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await SqlTranslation.RunAsync(args, o =>
        {
            o.BasePath = rootPath;
            o.AddTarget(new SqliteTranslationTarget());
            extra?.Invoke(o);
        }, stdout, stderr).ConfigureAwait(false);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"larasharp-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }
}
