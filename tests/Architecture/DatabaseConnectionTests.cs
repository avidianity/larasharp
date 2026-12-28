using Larasharp.Framework.Console;
using System.Text.RegularExpressions;
using Xunit;

namespace Larasharp.Tests.Architecture;

/// <summary>
/// The connection without a name belongs to the current work, for example to a tenant.
/// Framework code that needs the central database must ask for it, so it never writes its own tables to a tenant.
/// </summary>
public sealed partial class DatabaseConnectionTests
{
    /// <summary>Files that ask a database manager for a connection by a name that is never blank.</summary>
    private static readonly string[] NamedCalls = ["Bootstrap/DatabaseRuleChecker.cs", "Database/MigrationCommand.cs"];

    /// <summary>Files that intentionally write to the database of the current scope, such as a tenant database.</summary>
    private static readonly string[] CurrentScopeCalls = ["Notifications.Database/Drivers/DatabaseNotificationStore.cs"];

    /// <summary>Files that ask another manager, which has no central connection.</summary>
    private static readonly string[] OtherManagers = ["Redis/RedisServiceProvider.cs"];

    [Fact]
    public void FrameworkCodeAsksForTheCentralConnectionByItsMethod()
    {
        var root = Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "framework");
        var sources = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(root, path).Replace('\\', '/'), Path: path))
            .Where(static file => !file.Name.Contains("/obj/", StringComparison.Ordinal) && !file.Name.Contains("/bin/", StringComparison.Ordinal))
            .Select(static file => (file.Name, Text: File.ReadAllText(file.Path)))
            .ToArray();

        Assert.Equal([.. NamedCalls.Concat(CurrentScopeCalls).Order(StringComparer.Ordinal)], Matching(DatabaseManager(), AnyCall()));
        Assert.Equal([.. OtherManagers.Concat(CurrentScopeCalls).Order(StringComparer.Ordinal)], Matching(CallWithoutName()));

        string[] Matching(params Regex[] patterns) =>
            [.. sources.Where(file => patterns.All(pattern => pattern.IsMatch(file.Text))).Select(static file => file.Name).Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData("manager.Connection()", true)]
    [InlineData("manager?.Connection( null )", true)]
    [InlineData("manager\n    .Connection(name: null)", true)]
    [InlineData("services.Database.Connection(\"\")", true)]
    [InlineData("manager.Connection(string.Empty)", true)]
    [InlineData("manager.Connection(default)", true)]
    [InlineData("manager.Connection(\"reports\")", false)]
    [InlineData("manager.CentralConnection()", false)]
    public void CallsWithoutANameAreRecognized(string code, bool expected) => Assert.Equal(expected, CallWithoutName().IsMatch(code));

    [GeneratedRegex(@"\bI?DatabaseManager\b|\bServices\.Database\b", RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseManager();

    [GeneratedRegex(@"\.Connection\(", RegexOptions.CultureInvariant)]
    private static partial Regex AnyCall();

    [GeneratedRegex(@"\.Connection\(\s*(name:\s*)?(null|default|string\.Empty|""\s*"")?\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex CallWithoutName();
}
