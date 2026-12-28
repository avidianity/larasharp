using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class SettingReaderTests
{
    [Fact]
    public void TwoCallsInOneReaderStillCount()
    {
        var readers = Inspect("""
            const string Key = "CACHE_STORE";
            _ = env.String(Key, "");
            _ = env.OptionalString("CACHE_STORE");
            """);
        Assert.Contains("CACHE_STORE", Assert.Single(readers.Duplicates()).Key, StringComparison.Ordinal);
    }

    [Fact]
    public void ProcessAndTypedReadsShareOneKey()
    {
        var readers = Inspect("""
            _ = env.String("CACHE_STORE", "");
            _ = Environment.GetEnvironmentVariable("CACHE_STORE");
            """);
        Assert.Single(readers.Duplicates());
    }

    [Theory]
    [InlineData("Database.Postgres", "Database.Sqlite", "DB_DATABASE", true)]
    [InlineData("Database.Sqlite", "Database.Sqlite", "DB_DATABASE", false)]
    [InlineData("Database.Postgres", "Database.Sqlite", "CACHE_STORE", false)]
    [InlineData("Database.Postgres", "Cache", "DB_DATABASE", false)]
    public void SharedKeysRequireBothSpecificDrivers(string first, string second, string key, bool allowed)
    {
        var readers = new SettingReaders([EnvironmentSource(), Reader(first, "First"), Reader(second, "Second")]);
        Assert.Equal(allowed, !readers.Duplicates().Any());

        SourceFile Reader(string package, string name) => SourceFile.ParseText($"framework/{package}/{name}.cs", $$"""
            using Larasharp.Framework.Configuration;
            class {{name}} { string Read(Env env) => env.String("{{key}}", ""); }
            """);
    }

    [Theory]
    [InlineData("""_ = bool.TryParse(env.String("AUDIT_FLAG", ""), out _);""")]
    [InlineData("""var text = env.OptionalString("VALUE"); _ = int.Parse(text);""")]
    [InlineData("""var source = env; _ = source.String("ITEMS", "").Split(',');""")]
    [InlineData("""_ = env.OptionalString("ITEMS")?.Split(',');""")]
    [InlineData("""if (env.OptionalString("FLAG") is { } flag) _ = bool.TryParse(flag, out _);""")]
    [InlineData("""if (settings.Raw.TryGetValue("CACHE_STORE", out var store)) _ = store.Split(',');""")]
    [InlineData("""switch (env.OptionalString("FLAG")) { case string flag: _ = bool.Parse(flag); break; }""")]
    [InlineData("""bool Read() => env.OptionalString("FLAG") switch { string flag => bool.Parse(flag), _ => false };""")]
    [InlineData("""var raw = settings.Raw; if (raw.TryGetValue("KEY", out var value)) _ = value.Split(',');""")]
    [InlineData("""string store; if (settings.Raw.TryGetValue("CACHE_STORE", out store)) _ = store.Split(',');""")]
    [InlineData("""_ = bool.Parse(env.OptionalString("FLAG") ?? "false");""")]
    [InlineData("""_ = bool.Parse(env.OptionalString("FLAG")!);""")]
    [InlineData("""_ = bool.TryParse(env.String("AUDIT_FLAG", "").Trim(), out _);""")]
    [InlineData("""var text = env.String("ITEMS", "").TrimStart().TrimEnd(); _ = text.Split(',');""")]
    [InlineData("""_ = bool.Parse(env.OptionalString("FLAG")?.Trim() ?? "false");""")]
    public void ParsingFollowsTheValueInAnyFile(string code) => Assert.Single(Inspect(code).Parsing);

    [Theory]
    [InlineData("""_ = env.Bool("FLAG", true); _ = int.Parse("42");""")]
    [InlineData("""var name = env.String("ROUTE", "main"); if (routes.TryGetValue(name, out var route)) _ = route.Split(',');""")]
    [InlineData("""var route = routes[env.String("ROUTE", "main")]; _ = route.Split(',');""")]
    [InlineData("""var route = Resolve(env.String("ROUTE", "main")); _ = route.Split(',');""")]
    [InlineData("""var log = $"Route: {env.String("ROUTE", "main")}"; _ = log.Split(',');""")]
    [InlineData("""_ = Resolve(env.String("ROUTE", "main")).Split(',');""")]
    public void UnrelatedParsingInAReaderIsAllowed(string code) => Assert.Empty(Inspect(code).Parsing);

    [Theory]
    [InlineData("""settings.Raw.TryGetValue("CACHE_STORE", out var store);""")]
    [InlineData("""var raw = settings.Raw; raw.TryGetValue("CACHE_STORE", out var store);""")]
    [InlineData("""var raw = settings.Raw; _ = raw["CACHE_STORE"];""")]
    public void RawLookupCountsAsAReader(string code) =>
        Assert.Single(Inspect("""_ = env.String("CACHE_STORE", ""); """ + code).Duplicates());

    [Fact]
    public void DomainParsersAreAllowed() =>
        Assert.Empty(Inspect("""_ = CronExpression.Parse(env.String("JOB_CRON", "* * * * *"));""").Parsing);

    private static SourceFile EnvironmentSource() =>
        SourceFile.ParseText("framework/Configuration/Env.cs", Repository.Read("framework/Configuration/Env.cs"));

    private static SettingReaders Inspect(string code) => new([
        EnvironmentSource(),
        SourceFile.ParseText("framework/Cache/OrdinaryReader.cs", $$"""
            using Larasharp.Framework.Configuration;
            class SettingsStore { internal IReadOnlyDictionary<string, string> Raw { get; } }
            class CronExpression { public static CronExpression Parse(string text) => new(); }
            class OrdinaryReader
            {
                string Resolve(string name) => "route";
                void Read(Env env, SettingsStore settings, Dictionary<string, string> routes) { {{code}} }
            }
            """),
    ]);
}
