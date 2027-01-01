using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class SqlTests
{
    private const string Create = @"\bcreate\s+(or\s+replace\s+)?((unlogged|virtual|foreign)\s+)?table\b\s*(if\s+not\s+exists\s+)?";
    private const string Table = @"(?<table>[\w.""]+)";
    private const string Columns = @"\s*(\(|(as|partition|using)\b)";
    private const string Loader = "framework/Database/SqlFileCatalog.cs";
    private const string DriverContract = "framework/Testing/DriverChecks/DatabaseDriverContract.cs";

    /// <summary>These load a text, a stub, a script or a translation, and no SQL.</summary>
    private static readonly string[] OtherLoaders =
    [
        "framework/Bootstrap/Console/Commands/Configuration/LangPublishCommand.cs",
        "framework/Console/CommandMessages.cs",
        "framework/Console/Generators/StubGenerator.cs",
        "framework/Http/MessageCatalog.cs",
        "framework/Queue.Redis/QueueLua.cs",
    ];

    /// <summary>The migrator needs its own table before it can run the first migration.</summary>
    private static readonly string[] Bootstrap =
        ["framework/Database.Postgres/Sql/pgsql/bootstrap.sql", "framework/Database.Sqlite/Sql/sqlite/bootstrap.sql", "framework/Cache.Database/Sql/sqlite/schema.sql"];

    private static readonly string[] Files =
        [.. new[] { "app", "database", "framework", "installer" }.SelectMany(static folder => Repository.Files(folder, ".sql"))];

    [Fact]
    public void OnePlaceLoadsEmbeddedSql() => KnownViolations.Check("sql-loaders",
        $"only {Loader} reads an embedded SQL file.",
        "use EmbeddedSql of the Database package. A loader of something other than SQL gets a line in OtherLoaders of SqlTests.cs.",
        from file in SourceFile.Framework
        where file.Path != Loader && !OtherLoaders.Contains(file.Path, StringComparer.Ordinal)
        from name in file.Syntax.DescendantNodes().OfType<SimpleNameSyntax>()
        where name.Identifier.ValueText == "GetManifestResourceStream"
        select file.Report(name.Identifier, name.Identifier.ValueText));

    /// <summary>Reads the built assemblies, because code can construct a type without naming it.</summary>
    [Fact]
    public void OnlyDatabaseConstructsTheLoader() => KnownViolations.Check("sql-constructors",
        "only the Database package constructs EmbeddedSql.",
        "ask PackageSqlFiles for the SQL of the package.",
        from package in FrameworkPackage.All.Values
        where BuiltAssembly.All[package.Name].Uses.Any(static use => use.StartsWith("Larasharp.Framework.Database.EmbeddedSql::.ctor ", StringComparison.Ordinal))
        select new Violation($"{package.Name} constructs EmbeddedSql", package.ProjectPath));

    [Fact]
    public void SqlFilesLiveInTheFolderOfTheirDriver() => KnownViolations.Check("sql-folders",
        "a SQL file is in Sql/<driver>/ of its package or in its migrations folder, or in a migrations folder of the application.",
        "move the file, and correct its EmbeddedResource line in the project file.",
        from path in Files
        where !DriverNames.Databases.Contains(SqlFolder().Match(path).Groups["driver"].Value, StringComparer.Ordinal)
        select new Violation(path, path));

    [Theory]
    [InlineData("framework/Example/Sql/sqlite/read.sql", "sqlite")]
    [InlineData("framework/Example/Sql/sqlite/migrations/1_create.sql", "sqlite")]
    [InlineData("framework/Example/Queries/sqlite/read.sql", "")]
    [InlineData("framework/Example/migrations/sqlite/1_create.sql", "")]
    [InlineData("framework/Example/Other/Sql/sqlite/read.sql", "")]
    public void FrameworkSqlRequiresTheFullPackagePath(string path, string expected) =>
        Assert.Equal(expected, SqlFolder().Match(path).Groups["driver"].Value);

    [Fact]
    public void OnlyMigrationsCreateTables() => KnownViolations.Check("create-table",
        "only a migration creates a table, because the application may have no right to do it.",
        "write a migration for the table. The application publishes and runs it.",
        FindInSql().Concat(FindInCode()));

    /// <summary>An exception for a file that moved would hide a new file in the old place.</summary>
    [Fact]
    public void EveryExceptionNamesARealFile() =>
        Assert.All(OtherLoaders.Concat(Bootstrap).Append(Loader).Append(DriverContract), static path => Assert.True(File.Exists(Path.Combine(Repository.Root, path)),
            $"{path} does not exist. Correct or delete it in tests/Architecture/Boundaries/SqlTests.cs."));

    private static IEnumerable<Violation> FindInSql() =>
        from path in Files
        where !Migrations().IsMatch(path) && !Bootstrap.Contains(path, StringComparer.Ordinal)
        from table in FindTables(Repository.Read(path), CreateTable())
        select new Violation($"{path} | {table}", path);

    /// <summary>
    /// The translator writes migrations of another database, DatabaseDriverContract verifies drivers against a scratch table, and
    /// Testing.Runner owns its local gitignored TIA index database outside the application database.
    /// </summary>
    private static IEnumerable<Violation> FindInCode() =>
        from file in SourceFile.Framework
        where file.Package is not ("Database.Translation" or "Testing.Runner") && file.Path != DriverContract
        from text in file.Strings()
        from table in FindTables(text.ValueText, text.IsKind(SyntaxKind.InterpolatedStringTextToken) ? InterpolatedTable() : TableWithColumns())
        select file.Report(text, table);

    private static IEnumerable<string> FindTables(string sql, Regex create) => create.Matches(Comment().Replace(sql, ""))
        .Select(static match => match.Groups["table"].Value is { Length: > 0 } table ? table : "a table with a computed name");

    [Theory]
    [InlineData("You must create table definitions first.", "")]
    [InlineData("create temp table copied (id int)", "")]
    [InlineData("create table if not exists jobs (id int)", "jobs")]
    [InlineData("CREATE UNLOGGED TABLE framework.jobs AS SELECT 1", "framework.jobs")]
    public void ATableCountsOnlyInAStatement(string text, string expected) =>
        Assert.Equal(expected, string.Join(' ', FindTables(text, TableWithColumns())));

    [GeneratedRegex(@"^(framework/[^/]+/Sql/(?<driver>[a-z]+)(/migrations(/tenant)?)?|(?!framework/)(.+/)?[Mm]igrations/(?<driver>[a-z]+)|database/queries/(?<driver>[a-z]+))/[^/]+\.sql$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex SqlFolder();

    [GeneratedRegex("/[Mm]igrations/", RegexOptions.CultureInvariant)]
    private static partial Regex Migrations();

    /// <summary>A temporary table is gone with the connection, so it does not count.</summary>
    [GeneratedRegex(Create + Table + "?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex CreateTable();

    /// <summary>In code the words may also be a sentence, so the columns or a query must follow.</summary>
    [GeneratedRegex(Create + Table + Columns, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex TableWithColumns();

    /// <summary>The name of the table may be a value, and then the text ends before it.</summary>
    [GeneratedRegex(Create + "(" + Table + Columns + @"|[""\[]?$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex InterpolatedTable();

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Comment();
}
