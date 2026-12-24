using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks that the migrations which the installer copies into an application need no <c>SkipFile</c> entry.</summary>
public sealed class SqliteFrameworkMigrationTests
{
    private const string History = "20260101000000_history.sql";
    private const string Jobs = "20260101000001_jobs.sql";
    private const string ReadyIndex = "20261222000000_jobs_ready_index.sql";
    private const string Own = "20270101000000_invoices.sql";

    [Fact]
    public async Task TheFrameworkFilesAreSkippedWithANote()
    {
        using var project = new Project();

        var (code, stdout, stderr) = await project.TranslateAsync();

        Assert.Equal((0, ""), (code, stderr));
        foreach (var name in new[] { History, Jobs, ReadyIndex })
        {
            Assert.Contains($"Note: database/migrations/pgsql/{name} [sqlite]: skipped this Larasharp migration, because", stdout, StringComparison.Ordinal);
            Assert.Contains($"Skipped: database/migrations/sqlite/{name}", stdout, StringComparison.Ordinal);
            Assert.False(File.Exists(project.PathOf("sqlite", name)));
        }
        Assert.True(File.Exists(project.PathOf("sqlite", Own)));
        Assert.Contains("up to date", (await project.TranslateAsync("--check")).Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(History, "\ncreate table public.notes (id int primary key);")]
    [InlineData(History, "\ninsert into public.security_audit (actor) values ('x');")]
    [InlineData(Jobs, "\ncreate table framework.widgets (id int primary key);")]
    [InlineData(ReadyIndex, "\ncreate index extra on invoices (note);")]
    public async Task AnAddedStatementMakesItAFileOfTheApplication(string name, string added)
    {
        using var project = new Project();
        await File.AppendAllTextAsync(project.PathOf("pgsql", name), added, TestContext.Current.CancellationToken);

        var (code, _, stderr) = await project.TranslateAsync();

        Assert.Equal(1, code);
        Assert.Contains($"database/migrations/pgsql/{name}:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOwnFileWithAFrameworkNameIsTranslated()
    {
        using var project = new Project();
        foreach (var name in new[] { History, Jobs, ReadyIndex })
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

    /// <summary>A project folder with the three framework migrations and one migration of the application.</summary>
    private sealed class Project : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        internal Project()
        {
            Directory.CreateDirectory(PathOf("pgsql", ""));
            Directory.CreateDirectory(PathOf("sqlite", ""));
            foreach (var name in new[] { History, Jobs, ReadyIndex })
                File.Copy(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "database", "migrations", "pgsql", name), PathOf("pgsql", name));
            File.WriteAllText(PathOf("pgsql", Own), "create table invoices (id int primary key, note text);");
        }

        internal string PathOf(string driver, string name) => Path.Combine(workspace.Root, "database", "migrations", driver, name);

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
