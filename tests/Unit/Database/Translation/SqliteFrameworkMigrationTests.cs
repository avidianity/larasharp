using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Larasharp.Framework.Database.Targets.Sqlite;
using Larasharp.Tests.Support.Core;
using PgSqlParser;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks that the migrations which the installer copies into an application need no <c>SkipFile</c> entry.</summary>
public sealed class SqliteFrameworkMigrationTests
{
    private const string History = "20260101000000_history.sql";
    private const string Jobs = "20260101000001_jobs.sql";
    private const string ReadyIndex = "20261222000000_jobs_ready_index.sql";
    private const string CacheMigration = "20261227000000_cache.sql";
    private const string Own = "20270101000000_invoices.sql";

    [Theory]
    [InlineData(CacheMigration)]
    [InlineData(ReadyIndex)]
    public async Task PublishedPackageMigrationsFollowTheirContents(string original)
    {
        using var project = new Project();
        var published = "20271231010203" + original[14..];
        File.Move(project.PathOf("pgsql", original), project.PathOf("pgsql", published));
        var (code, stdout, stderr) = await project.TranslateAsync();
        Assert.Equal((0, ""), (code, stderr));
        Assert.Contains($"Skipped: database/migrations/sqlite/{published}", stdout, StringComparison.Ordinal);
        await project.EditAsync(published, sql => sql + "\ncreate table extra (id integer);");
        Assert.Equal(1, (await project.TranslateAsync()).Code);
    }

    [Fact]
    public async Task PublishedNamesAloneNeverSkipApplicationSql()
    {
        using var project = new Project();
        const string name = "20271231010203_cache.sql";
        await File.WriteAllTextAsync(project.PathOf("pgsql", name), "create table own_cache (id int primary key);", TestContext.Current.CancellationToken);
        Assert.Equal(0, (await project.TranslateAsync()).Code);
        Assert.True(File.Exists(project.PathOf("sqlite", name)));
    }

    [Fact]
    public async Task TheFrameworkFilesAreSkippedWithANote()
    {
        using var project = new Project();

        var (code, stdout, stderr) = await project.TranslateAsync();

        Assert.Equal((0, ""), (code, stderr));
        foreach (var name in new[] { History, Jobs, ReadyIndex, CacheMigration })
        {
            Assert.Contains($"Note: database/migrations/pgsql/{name} [sqlite]: skipped this Larasharp migration, because", stdout, StringComparison.Ordinal);
            Assert.Contains($"Skipped: database/migrations/sqlite/{name}", stdout, StringComparison.Ordinal);
            Assert.False(File.Exists(project.PathOf("sqlite", name)));
        }
        Assert.True(File.Exists(project.PathOf("sqlite", Own)));
        Assert.Contains("up to date", (await project.TranslateAsync("--check")).Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(History, "event text not null check", "extra text, event text not null check")]
    [InlineData(History, "Security audit is append-only", "Audit is append-only")]
    [InlineData(History, "return new;", "new.actor := 'x'; return new;")]
    [InlineData(History, "drop schema history;", "")]
    [InlineData(Jobs, "create table if not exists framework.failed_jobs", "create table framework.failed_jobs")]
    [InlineData(ReadyIndex, "framework.jobs", "framework.jobs_archive")]
    [InlineData(CacheMigration, "framework.cache_locks", "framework.other_locks")]
    public async Task AnEditedFrameworkFileMustBeSkippedOrWrittenByHand(string name, string text, string replacement)
    {
        using var project = new Project();
        await project.EditAsync(name, sql => sql.Replace(text, replacement, StringComparison.Ordinal));

        var (code, stdout, stderr) = await project.TranslateAsync();

        Assert.Equal(1, code);
        Assert.Contains($"database/migrations/pgsql/{name}:1", stderr, StringComparison.Ordinal);
        Assert.Contains("differs from the Larasharp migration of the same name", stderr, StringComparison.Ordinal);
        Assert.Contains($"options.SkipFile(\"sqlite\", \"{name}\"", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain($"{name} [sqlite]", stdout, StringComparison.Ordinal);
        Assert.Equal(0, (await project.TranslateAsync(configure: o => o.SkipFile("sqlite", name, "PostgreSQL only"))).Code);
    }

    [Theory]
    [InlineData(History)]
    [InlineData(Jobs)]
    [InlineData(ReadyIndex)]
    [InlineData(CacheMigration)]
    public async Task TheKnownFingerprintBelongsToTheFrameworkFile(string name)
    {
        var path = Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "database", "migrations", "pgsql", name);
        var file = SqliteTranslationTargetTests.Parse(name, SqlFileKind.Migration, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        var functions = file.UpStatements.Where(static s => s.RawStmt.Stmt?.Unwrap() is CreateFunctionStmt { Funcname: [_, { String.Sval: "capture" }] }).ToArray();

        Assert.True(SqliteFrameworkMigrations.ExplainSkip(file) is not null, $"The fingerprint is {SqliteFrameworkMigrations.FingerprintOf(file)}.");
        Assert.All(functions, static f => Assert.True(SqliteFrameworkMigrations.IsCaptureFunction(f), $"The fingerprint is {f.Fingerprint}."));
        Assert.Equal(name == History ? 1 : 0, functions.Length);
    }

    [Fact]
    public async Task WhitespaceAndCommentsAreNotAnEdit()
    {
        using var project = new Project();
        foreach (var name in new[] { History, Jobs, ReadyIndex, CacheMigration })
            await project.EditAsync(name, static sql => "-- Ours.\n" + string.Join("\r\n\r\n", sql.Split('\n')
                .Select(static line => line.StartsWith("-- +migrate", StringComparison.Ordinal) ? line : $"  {line} -- note")));

        var (code, stdout, stderr) = await project.TranslateAsync();

        Assert.Equal((0, ""), (code, stderr));
        Assert.Contains($"Skipped: database/migrations/sqlite/{History}", stdout, StringComparison.Ordinal);
    }

    /// <summary>The application's own columns do not change what the unedited <c>history.capture()</c> does.</summary>
    [Theory]
    [InlineData("event text not null check", "extra text, event text not null check", 0)]
    [InlineData("return null;", "return new;", 1)]
    public async Task HistoryTriggersAreLeftOutOnlyForTheFunctionOfTheFramework(string text, string replacement, int expected)
    {
        using var project = new Project();
        await project.EditAsync(History, sql => sql.Replace(text, replacement, StringComparison.Ordinal));
        await project.EditAsync(Own, static sql => sql + "create trigger h after insert on invoices for each row execute function history.capture();");

        var (code, _, stderr) = await project.TranslateAsync(configure: static o => o.SkipFile("sqlite", History, "PostgreSQL only"));

        Assert.True(expected == code, stderr);
    }

    [Theory]
    [InlineData(History, "\ncreate table public.notes (id int primary key);")]
    [InlineData(History, "\ninsert into public.security_audit (actor) values ('x');")]
    [InlineData(Jobs, "\ncreate table framework.widgets (id int primary key);")]
    [InlineData(ReadyIndex, "\ncreate index extra on invoices (note);")]
    [InlineData(CacheMigration, "\ncreate table framework.other_locks (id integer);")]
    public async Task AnAddedStatementMakesItAFileOfTheApplication(string name, string added)
    {
        using var project = new Project();
        await project.EditAsync(name, sql => sql + added);

        var (code, _, stderr) = await project.TranslateAsync();

        Assert.Equal(1, code);
        Assert.Contains($"database/migrations/pgsql/{name}:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOwnFileWithAFrameworkNameIsTranslated()
    {
        using var project = new Project();
        foreach (var name in new[] { History, Jobs, ReadyIndex, CacheMigration })
            await File.WriteAllTextAsync(project.PathOf("pgsql", name), $"create table t{name[..14]}{name.Length} (id int primary key);", TestContext.Current.CancellationToken);

        var (code, stdout, _) = await project.TranslateAsync();

        Assert.Equal(0, code);
        Assert.DoesNotContain("Skipped:", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(project.PathOf("sqlite", Jobs)));
    }

    [Fact]
    public async Task AHandwrittenVersionAndAnExplicitSkipComeFirst()
    {
        using var project = new Project();
        await File.WriteAllTextAsync(project.PathOf("sqlite", Jobs), "CREATE TABLE my_jobs (id INTEGER PRIMARY KEY);", TestContext.Current.CancellationToken);

        var (code, stdout, stderr) = await project.TranslateAsync(configure: static o => o.SkipFile("sqlite", History, "my reason"));

        Assert.Equal(0, code);
        Assert.Contains($"Handwritten (preserved): database/migrations/sqlite/{Jobs}", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain($"{Jobs} [sqlite]", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain($"{History} [sqlite]", stdout, StringComparison.Ordinal);
        Assert.Contains($"Skipped: database/migrations/sqlite/{History}", stdout, StringComparison.Ordinal);
    }

    /// <summary>A project folder with the framework migrations and one migration of the application.</summary>
    private sealed class Project : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        internal Project()
        {
            Directory.CreateDirectory(PathOf("pgsql", ""));
            Directory.CreateDirectory(PathOf("sqlite", ""));
            foreach (var name in new[] { History, Jobs, ReadyIndex, CacheMigration })
                File.Copy(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "database", "migrations", "pgsql", name), PathOf("pgsql", name));
            File.WriteAllText(PathOf("pgsql", Own), "create table invoices (id int primary key, note text);");
        }

        internal string PathOf(string driver, string name) => Path.Combine(workspace.Root, "database", "migrations", driver, name);

        internal async Task EditAsync(string name, Func<string, string> edit)
        {
            var path = PathOf("pgsql", name);
            var original = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            var edited = edit(original);
            Assert.NotEqual(original, edited);
            await File.WriteAllTextAsync(path, edited).ConfigureAwait(false);
        }

        internal async Task<(int Code, string Stdout, string Stderr)> TranslateAsync(string? argument = null, Action<SqlTranslationOptions>? configure = null)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = await SqlTranslation.RunAsync(argument is null ? [] : [argument], options =>
            {
                options.BasePath = workspace.Root;
                options.AddTarget(new SqliteTranslationTarget());
                configure?.Invoke(options);
            }, stdout, stderr).ConfigureAwait(false);
            return (code, stdout.ToString(), stderr.ToString());
        }

        public void Dispose() => workspace.Dispose();
    }
}
