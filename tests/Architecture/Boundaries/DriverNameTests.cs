using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class DriverNameTests
{
    /// <summary>Cells work only with a queue in the central database, so their check for that name is right.</summary>
    private static readonly (string Package, string Word) Cells = ("Tenancy.Cells", "database");

    [Fact]
    public void OnlyTheOwnerOfADriverNamesIt() => KnownViolations.Check("driver-names",
        "only the package of a driver may contain its name, in code and in messages.",
        "ask the driver for a capability, or register it by its key in its own package. In a message, say what is needed, such as "
            + "'a shared cache store'. The owners of each name are in tests/Architecture/Boundaries/DriverNames.cs.",
        from file in SourceFile.Framework
        where file.Path != DriverNames.PackageTable
        from text in file.Strings()
        from name in DriverNames.FindForeign(file.Package, text.ValueText)
        select file.Report(text, name));

    /// <summary>Each identifier counts once in a file, because a second use of it adds no second problem.</summary>
    [Fact]
    public void OnlyTheOwnerOfADriverHasItInAnIdentifier() => KnownViolations.Check("driver-identifiers",
        "only the package of a driver has types, members and variables with its name.",
        "move the code into the package of the driver, or name it after the capability that it needs.",
        from file in SourceFile.Framework
        where file.Path != DriverNames.PackageTable
        from same in file.Identifiers().GroupBy(static token => token.ValueText, StringComparer.Ordinal)
        where DriverNames.FindForeign(file.Package, same.Key).Any()
        select new Violation($"{file.Path} | {same.Key}", file.Locate(same.First())));

    [Fact]
    public void NoCodeDecidesByTheNameOfABuiltInDriver() => KnownViolations.Check("driver-choices",
        "code asks a driver what it can do, and does not compare its name with 'array', 'database', 'sync' and similar.",
        "add the capability to the contract of the driver, and ask for it. A list, a constant or a pattern is the same decision.",
        from file in SourceFile.Framework
        from choice in DriverChoices.Find(file)
        where !(file.Package.StartsWith(Cells.Package, StringComparison.Ordinal) && choice.Word == Cells.Word)
        select file.Report(choice.Place, choice.Word));

    [Fact]
    public void CoreBroadcastingDoesNotSignOutboundRequests() =>
        Assert.DoesNotContain(SourceFile.Framework.Where(static file => file.Package == "Broadcasting")
            .SelectMany(static file => file.Identifiers()), static token => token.ValueText is "BuildRestQueryString" or "ComputeBodyMd5");

    [Theory]
    [InlineData("options.Driver == \"sync\"", "sync")]
    [InlineData("new[] { \"sync\", \"null\" }.Contains(options.Default)", "sync null")]
    [InlineData("options is { Driver: \"sync\" or \"null\" }", "sync null")]
    [InlineData("options.Cache.Store.StartsWith(\"file\")", "file")]
    [InlineData("driver?.Trim() == \"log\"", "log")]
    [InlineData("driverName == \"sync\"", "sync")]
    [InlineData("options.StoreName == \"array\"", "array")]
    [InlineData("connectionName is \"database\"", "database")]
    [InlineData("fileName == \"log\"", "")]
    [InlineData("driver == Constant", "array")]
    [InlineData("List.Contains(driver)", "file local")]
    [InlineData("Map[options.Store]", "database")]
    [InlineData("Map.TryGetValue(options.Store, out _)", "database")]
    [InlineData("driver switch { \"sync\" or \"null\" => 1, _ => 0 }", "sync null")]
    [InlineData("options.Disk.Kind == \"file\"", "")]
    [InlineData("driver switch { _ => \"sync\" }", "")]
    [InlineData("Register(\"array\", driver)", "")]
    public void AChoiceIsFoundInEachForm(string expression, string expected) => Assert.Equal(expected, FindChoices($"object A() => {expression};"));

    [Theory]
    [InlineData("case \"sync\": break;", "sync")]
    [InlineData("case \"sync\" or \"null\": break;", "sync null")]
    [InlineData("case \"sync\" when true: break;", "sync")]
    [InlineData("case { Length: 1 } when Name == \"sync\": break;", "")]
    public void AChoiceIsFoundInALabel(string label, string expected) => Assert.Equal(expected, FindChoices($"void A() {{ switch (driver) {{ {label} }} }}"));

    [Theory]
    [InlineData("Set CACHE_STORE=redis, or PostgreSQL.", "redis postgresql")]
    [InlineData("database.connections.pgsql.driver", "pgsql")]
    [InlineData("REDIS_CONNECTION", "redis")]
    [InlineData("DB_SQLITE_DIR", "sqlite")]
    [InlineData("pusher:ping", "")]
    [InlineData("pusher", "pusher")]
    [InlineData("rediscover the azurite", "")]
    [InlineData("redis_cluster RedisCache sqlite3", "redis redis sqlite")]
    [InlineData("rediss://cache:6380", "rediss")]
    [InlineData("RedisServer", "redis")]
    [InlineData("NpgsqlException", "npgsql")]
    [InlineData("IsSqlite", "sqlite")]
    [InlineData("argon2 argon2id ArgonMemory", "argon2 argon2id argon")]
    [InlineData("pusher_internal", "")]
    [InlineData("Leave some slack", "")]
    [InlineData("slack", "slack")]
    public void AWordCountsOnlyWhenItMeansTheDriver(string text, string expected) =>
        Assert.Equal(expected, string.Join(' ', DriverNames.FindForeign("Cache", text)));

    private static string FindChoices(string member)
    {
        const string Fields = "const string Constant = \"array\"; static readonly string[] List = [\"file\", \"local\"]; "
            + "static readonly Dictionary<string, int> Map = new() { [\"database\"] = 1 };";
        return string.Join(' ', DriverChoices.Find(SourceFile.ParseText("framework/Cache/A.cs", $"class A {{ {Fields} {member} }}"))
            .Select(static choice => choice.Word));
    }
}
