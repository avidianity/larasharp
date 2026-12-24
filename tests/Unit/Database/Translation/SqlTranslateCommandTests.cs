using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using System.Diagnostics;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlTranslateCommandTests
{
    [Fact]
    public async Task WritesIsIdempotentAndCheckDetectsMissingStaleAndOrphanedFiles()
    {
        using var dir = new TempDir();
        WriteSource(dir.Path, "migrations", "20260101000001_items.sql",
            "-- +migrate Up\ncreate table items (id bigint primary key, name text not null);\n-- +migrate Down\ndrop table items;\n");
        WriteSource(dir.Path, "queries", "seed.sql",
            "insert into items (id, name) values (1, 'alpha');\n");

        var (checkMissingCode, checkMissingOut) = await RunCommandAsync(dir.Path, "--to=sqlite", "--check");
        Assert.Equal(CommandExitCodes.Failure, checkMissingCode);
        Assert.Contains("Missing:", checkMissingOut, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir.Path, "database/migrations/sqlite/20260101000001_items.sql")));

        var (writeCode, writeOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, writeCode);
        Assert.Contains("Created:", writeOut, StringComparison.Ordinal);

        var targetMigration = Path.Combine(dir.Path, "database/migrations/sqlite/20260101000001_items.sql");
        var firstWriteTime = File.GetLastWriteTimeUtc(targetMigration);

        var (secondCode, secondOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, secondCode);
        Assert.Contains("Unchanged:", secondOut, StringComparison.Ordinal);
        Assert.Equal(firstWriteTime, File.GetLastWriteTimeUtc(targetMigration));

        var (checkOkCode, checkOkOut) = await RunCommandAsync(dir.Path, "--to=sqlite", "--check");
        Assert.Equal(CommandExitCodes.Success, checkOkCode);
        Assert.Contains("up to date", checkOkOut, StringComparison.Ordinal);

        // Modify source -> check reports out of date, then translate updates it
        WriteSource(dir.Path, "queries", "seed.sql",
            "insert into items (id, name) values (1, 'beta');\n");
        var (checkStaleCode, checkStaleOut) = await RunCommandAsync(dir.Path, "--to=sqlite", "--check");
        Assert.Equal(CommandExitCodes.Failure, checkStaleCode);
        Assert.Contains("Out of date:", checkStaleOut, StringComparison.Ordinal);

        var (updateCode, updateOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, updateCode);
        Assert.Contains("Updated:", updateOut, StringComparison.Ordinal);

        // Invalid --from reports error cleanly
        var (badFromCode, badFromOut) = await RunCommandAsync(dir.Path, "--from=mysql", "--to=sqlite");
        Assert.Equal(CommandExitCodes.Failure, badFromCode);
        Assert.Contains("Unsupported source dialect", badFromOut, StringComparison.Ordinal);

        // Remove source -> check reports orphaned, then translate deletes it
        File.Delete(Path.Combine(dir.Path, "database/queries/pgsql/seed.sql"));
        var (checkOrphanCode, checkOrphanOut) = await RunCommandAsync(dir.Path, "--to=sqlite", "--check");
        Assert.Equal(CommandExitCodes.Failure, checkOrphanCode);
        Assert.Contains("Orphaned:", checkOrphanOut, StringComparison.Ordinal);

        var (cleanCode, cleanOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, cleanCode);
        Assert.Contains("Deleted:", cleanOut, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir.Path, "database/queries/sqlite/seed.sql")));
    }

    [Fact]
    public async Task PreservesHandwrittenAndEditedFilesAndReportsWhenSourceChanged()
    {
        using var dir = new TempDir();
        var ct = TestContext.Current.CancellationToken;
        // Source uses untranslatable PL/pgSQL, but developer provides a handwritten SQLite migration
        WriteSource(dir.Path, "migrations", "20260101000000_custom.sql",
            "create function f() returns int language plpgsql as $$ begin return 1; end; $$;");
        var handwrittenMigration = Path.Combine(dir.Path, "database/migrations/sqlite/20260101000000_custom.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(handwrittenMigration)!);
        await File.WriteAllTextAsync(handwrittenMigration, "-- Handwritten SQLite migration\ncreate table custom (id integer primary key);\n", ct);

        WriteSource(dir.Path, "queries", "find.sql", "select 1;\n");

        var (firstCode, firstOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, firstCode);
        Assert.Contains("Handwritten (preserved):", firstOut, StringComparison.Ordinal);

        // Edit the generated query file so its body no longer matches Body-Hash
        var generatedQuery = Path.Combine(dir.Path, "database/queries/sqlite/find.sql");
        var originalContent = await File.ReadAllTextAsync(generatedQuery, ct);
        var editedContent = originalContent + "-- developer customization\n";
        await File.WriteAllTextAsync(generatedQuery, editedContent, ct);

        // Change source of the edited query file
        WriteSource(dir.Path, "queries", "find.sql", "select 2;\n");

        var (secondCode, secondOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, secondCode);
        Assert.Contains("source changed since generation", secondOut, StringComparison.Ordinal);
        Assert.Equal(editedContent, await File.ReadAllTextAsync(generatedQuery, ct));
        Assert.Contains("Handwritten SQLite migration", await File.ReadAllTextAsync(handwrittenMigration, ct), StringComparison.Ordinal);

        // Removing the source must not delete handwritten files
        File.Delete(Path.Combine(dir.Path, "database/queries/pgsql/find.sql"));
        var (afterDeleteCode, _) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, afterDeleteCode);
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
        var (okCode, _) = await RunCommandAsync(dir.Path, ["--to=sqlite,mysql"], extraTargets: [mysqlSuccess]);
        Assert.Equal(CommandExitCodes.Success, okCode);
        Assert.Equal(2, mysqlSuccess.ReceivedFiles.Count);
        Assert.True(File.Exists(Path.Combine(dir.Path, "database/migrations/sqlite/20260101000001_items.sql")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "database/migrations/mysql/20260101000001_items.sql")));

        // Now add a DROP statement that fails in the second target -> neither target writes anything
        using var dir2 = new TempDir();
        WriteSource(dir2.Path, "migrations", "20260101000001_items.sql",
            "create table items (id bigint primary key);\ndrop table items;\n");
        var mysqlFail = new FakeMysqlTranslationTarget(failOnDrop: true);

        var (failCode, failOut) = await RunCommandAsync(dir2.Path, ["--to=sqlite,mysql"], extraTargets: [mysqlFail]);
        Assert.Equal(CommandExitCodes.Failure, failCode);
        Assert.Contains("No files were written", failOut, StringComparison.Ordinal);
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

        var (noTargetCode, noTargetOut) = await RunCommandAsync(dir.Path);
        Assert.Equal(CommandExitCodes.Failure, noTargetCode);
        Assert.Contains("--to=sqlite", noTargetOut, StringComparison.Ordinal);

        var (badFromCode, badFromOut) = await RunCommandAsync(dir.Path, "--from=mysql", "--to=sqlite");
        Assert.Equal(CommandExitCodes.Failure, badFromCode);
        Assert.Contains("Unsupported source dialect", badFromOut, StringComparison.Ordinal);

        // Default target from SqlTranslationOptions.Targets works without --to
        var services = new ServiceCollection();
        var defaultProvider = new TranslationDatabaseServiceProvider();
        defaultProvider.Register(services);
        var configuredServices = new ServiceCollection();
        var configuredProvider = new TranslationDatabaseServiceProvider(o =>
        {
            o.BasePath = dir.Path;
            o.Targets.Add("sqlite");
        });
        configuredProvider.Register(configuredServices);
        var configuredSp = configuredServices.BuildServiceProvider();
        await using (configuredSp)
        {
            var registry = CommandRegistry.Create(dir.Path);
            foreach (var commandType in configuredProvider.Commands)
                registry.Register((Larasharp.Framework.Console.Contracts.ICommand)configuredSp.GetRequiredService(commandType));
            using var writer = new StringWriter();
            var defaultTargetCode = await registry.RunAsync(["sql:translate"], writer, writer, TextReader.Null, ct);
            Assert.Equal(CommandExitCodes.Success, defaultTargetCode);
        }

        var (okCode, _) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.Equal(CommandExitCodes.Success, okCode);
        var generatedBytes = await File.ReadAllBytesAsync(Path.Combine(dir.Path, "database/queries/sqlite/hello.sql"), ct);
        // Output must be UTF-8 without BOM and LF line endings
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

        var (translateCode, translateOut) = await RunCommandAsync(dir.Path, "--to=sqlite");
        Assert.True(translateCode == CommandExitCodes.Success, translateOut);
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

    [Fact]
    public async Task ConditionalDebugReferenceBuildsCleanlyInReleaseWithoutTranslationPackage()
    {
        using var dir = new TempDir();
        var repoRoot = ProjectRoot.Find(AppContext.BaseDirectory);
        var translationCsproj = Path.Combine(repoRoot, "framework", "Database.Translation", "Larasharp.Database.Translation.csproj");
        var foundationCsproj = Path.Combine(repoRoot, "framework", "Foundation", "Larasharp.Foundation.csproj");

        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="{foundationCsproj}" />
                <ProjectReference Include="{translationCsproj}" Condition="'$(Configuration)' == 'Debug'" />
              </ItemGroup>
            </Project>
            """;
        var program = """
            using Microsoft.Extensions.DependencyInjection;
            #if DEBUG
            using Larasharp.Framework.Database;
            #endif

            var services = new ServiceCollection();
            #if DEBUG
            new TranslationDatabaseServiceProvider(o => o.Targets.Add("sqlite")).Register(services);
            #endif
            Console.WriteLine("OK");
            """;

        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "ReleaseCheck.csproj"), csproj, ct);
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "Program.cs"), program, ct);

        var outDir = Path.Combine(dir.Path, "out");
        var psi = new ProcessStartInfo("dotnet", $"build \"{Path.Combine(dir.Path, "ReleaseCheck.csproj")}\" -c Release -o \"{outDir}\" --nologo -v q")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = System.Diagnostics.Process.Start(psi)!;
        var stdout = await process.StandardOutput.ReadToEndAsync(ct);
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        Assert.True(process.ExitCode == 0, $"Release build failed:\n{stdout}\n{stderr}");
        Assert.False(File.Exists(Path.Combine(outDir, "Larasharp.Database.Translation.dll")));
        Assert.False(File.Exists(Path.Combine(outDir, "pgsqlparser.dll")));
    }

    private static Task<(int ExitCode, string Output)> RunCommandAsync(
        string rootPath,
        params string[] args) =>
        RunCommandAsync(rootPath, args, extraTargets: null);

    private static async Task<(int ExitCode, string Output)> RunCommandAsync(
        string rootPath,
        string[] args,
        ISqlTranslationTarget[]? extraTargets)
    {
        var services = new ServiceCollection();
        var provider = new TranslationDatabaseServiceProvider(o => o.BasePath = rootPath);
        provider.Register(services);
        if (extraTargets is not null)
        {
            foreach (var extra in extraTargets)
                services.AddSqlTranslationTarget(extra);
        }

        var sp = services.BuildServiceProvider();
        await using (sp.ConfigureAwait(false))
        {
            var registry = CommandRegistry.Create(rootPath);
            foreach (var commandType in provider.Commands)
                registry.Register((Larasharp.Framework.Console.Contracts.ICommand)sp.GetRequiredService(commandType));
            using var writer = new StringWriter();
            var exitCode = await registry.RunAsync(
                ["sql:translate", .. args],
                writer,
                writer,
                TextReader.Null,
                TestContext.Current.CancellationToken).ConfigureAwait(false);
            return (exitCode, writer.ToString());
        }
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
