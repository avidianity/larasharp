using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class SqlTests
{
    private const string Loader = "framework/Database/SqlFileCatalog.cs";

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
        ["framework/Database/Queries/pgsql/bootstrap.sql", "framework/Database.Sqlite/Sql/sqlite/bootstrap.sql"];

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

    [Fact]
    public void SqlFilesLiveInTheFolderOfTheirDriver() => KnownViolations.Check("sql-folders",
        "a SQL file is in Sql/<driver>/ of its package, or in a migrations folder.",
        "move the file, and correct its EmbeddedResource line in the project file.",
        from path in Files
        where !DriverNames.Databases.Contains(SqlFolder().Match(path).Groups["driver"].Value, StringComparer.Ordinal)
        select new Violation(path, path));

    [Fact]
    public void OnlyMigrationsCreateTables() => KnownViolations.Check("create-table",
        "only a migration creates a table, because the application may have no right to do it.",
        "write a migration for the table. The application publishes and runs it.",
        FindInSql().Concat(FindInCode()));

    /// <summary>An exception for a file that moved would hide a new file in the old place.</summary>
    [Fact]
    public void EveryExceptionNamesARealFile() =>
        Assert.All(OtherLoaders.Concat(Bootstrap).Append(Loader), static path => Assert.True(File.Exists(Path.Combine(Repository.Root, path)),
            $"{path} does not exist. Correct or delete it in tests/Architecture/Boundaries/SqlTests.cs."));

    private static IEnumerable<Violation> FindInSql() =>
        from path in Files
        where !Migrations().IsMatch(path) && !Bootstrap.Contains(path, StringComparer.Ordinal)
        from table in FindTables(Repository.Read(path))
        select new Violation($"{path} | {table}", path);

    /// <summary>The translator writes the migrations of another database, so its code contains the words on purpose.</summary>
    private static IEnumerable<Violation> FindInCode() =>
        from file in SourceFile.Framework
        where file.Package != "Database.Translation"
        from text in file.Strings()
        from table in FindTables(text.ValueText)
        select file.Report(text, table);

    private static IEnumerable<string> FindTables(string sql) => CreateTable().Matches(Comment().Replace(sql, ""))
        .Select(static match => match.Groups["table"].Value is { Length: > 0 } table ? table : "a table with a computed name");

    [GeneratedRegex(@"^(framework/[^/]+/Sql/(?<driver>[a-z]+)|(.+/)?[Mm]igrations/(?<driver>[a-z]+)|database/queries/(?<driver>[a-z]+))/[^/]+\.sql$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex SqlFolder();

    [GeneratedRegex("/[Mm]igrations/", RegexOptions.CultureInvariant)]
    private static partial Regex Migrations();

    [GeneratedRegex(@"\bcreate\s+(or\s+replace\s+)?((global|local)\s+)?((temp|temporary|unlogged|virtual|foreign)\s+)?table\b\s*(if\s+not\s+exists\s+)?(?<table>[\w.""]+)?",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Comment();
}
