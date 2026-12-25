using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class DriverNameTests
{
    /// <summary>The table for the error "needs the package", which no code branches on.</summary>
    private const string Exception = "framework/Configuration/DriverPackages.cs";

    /// <summary>Cells work only with a queue in the central database, so their check for that name is right.</summary>
    private const string Cells = "Tenancy.Cells";

    [Fact]
    public void OnlyTheOwnerOfADriverNamesIt() => KnownViolations.Check("driver-names",
        "only the package of a driver may contain its name, in code and in messages.",
        "ask the driver for a capability, or register it by its key in its own package. In a message, say what is needed, such as "
            + "'a shared cache store'. The owners of each name are in tests/Architecture/Boundaries/DriverNames.cs.",
        from file in SourceFile.Framework
        where file.Path != Exception
        from text in file.Strings()
        from name in DriverNames.FindForeign(file.Package, text.ValueText)
        select file.Report(text, name));

    [Fact]
    public void NoCodeDecidesByTheNameOfABuiltInDriver() => KnownViolations.Check("driver-choices",
        "code asks a driver what it can do, and does not compare its name with 'array', 'database', 'sync' and similar.",
        "add the capability to the contract of the driver, and ask for it.",
        from file in SourceFile.Framework
        from text in file.Strings()
        where !file.Package.StartsWith(Cells, StringComparison.Ordinal) && DriverChoices.IsChoice(text)
        select file.Report(text, text.ValueText));

    [Theory]
    [InlineData("Set CACHE_STORE=redis, or PostgreSQL.", "redis postgresql")]
    [InlineData("database.connections.pgsql.driver", "pgsql")]
    [InlineData("REDIS_CONNECTION", "")]
    [InlineData("pusher:ping", "")]
    [InlineData("pusher", "pusher")]
    [InlineData("rediscover the azurite", "")]
    public void AWordCountsOnlyWhenItMeansTheDriver(string text, string expected) =>
        Assert.Equal(expected, string.Join(' ', DriverNames.FindForeign("Cache", text)));
}
