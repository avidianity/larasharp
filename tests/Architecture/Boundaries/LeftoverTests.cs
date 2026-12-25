using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Problems that the cleanup removes once, and that must not come back.</summary>
public sealed partial class LeftoverTests
{
    private const string Host = "framework/Bootstrap/ApplicationHost.cs";
    private static readonly string[] Parsers = ["bool", "decimal", "double", "Enum", "int", "long", "System.Enum", "TimeSpan", "Uri"];

    private static readonly SourceFile[] Application = [.. new[] { "app", "bootstrap", "config", "routes" }.SelectMany(SourceFile.Parse)];

    [Fact]
    public void TheOldWorkNotesStayAway()
    {
        var folder = Path.Combine(Repository.Root, "work");
        Assert.False(Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(), "The folder work/ is back. Delete it.");
        Assert.False(WorkFolder().IsMatch(Repository.Read("AGENTS.md")), "AGENTS.md mentions the folder work/, which does not exist.");
    }

    [Fact]
    public void OnlyTheFrameworkConfiguresHttp() => KnownViolations.Check("configure-http",
        $"one method configures HttpOptions from the settings, and it is ConfigureHttp in {Host}.",
        "delete the copy, and let the application change only what is different.",
        from file in SourceFile.Framework.Concat(Application)
        where file.Path != Host
        from method in file.Syntax.DescendantNodes().OfType<MethodDeclarationSyntax>()
        where method.Identifier.ValueText == "ConfigureHttp"
            && method.ParameterList.Parameters.Any(static parameter => parameter.Type?.ToString() == "HttpOptions")
        select file.Report(method.Identifier, "HttpOptions"));

    /// <summary>A file handles raw settings when it reads <c>Raw</c> of the application, or when its name says that it reads settings.</summary>
    [Fact]
    public void OnlyEnvParsesASetting() => KnownViolations.Check("raw-settings",
        "only Env turns the text of a setting into a number, a boolean or a list, so that every package reads it in the same way.",
        "read the setting with a method of Env.",
        from file in SourceFile.Framework
        where file.Path != "framework/Configuration/Env.cs" && ReadsSettings(file)
        from call in file.Syntax.DescendantNodes().OfType<InvocationExpressionSyntax>()
        where IsParser(call)
        select file.Report(call.GetFirstToken(), call.Expression.GetLastToken().ValueText));

    /// <summary>The seeder writes pairs of a name and a value, so the same value under two names is one setting with two names.</summary>
    [Fact]
    public void ASettingHasOneName() => KnownViolations.Check("setting-names",
        "a setting has one name in the configuration.",
        "keep one name and delete the other.",
        from file in SourceFile.Framework
        where file.Package == "Configuration"
        from same in FindPairs(file).GroupBy(static pair => pair.Value, StringComparer.Ordinal)
        from other in same.Skip(1)
        select new Violation($"{file.Path} | {other.Name} is also {same.First().Name}", file.Path));

    private static IEnumerable<(string Name, string Value)> FindPairs(SourceFile file) =>
        from pair in file.Syntax.DescendantNodes().OfType<TupleExpressionSyntax>()
        where pair.Arguments.Count == 2
        let name = pair.Arguments[0].Expression as LiteralExpressionSyntax
        where name is not null && pair.Arguments[1].Expression is not LiteralExpressionSyntax
        select (name.Token.ValueText, pair.Arguments[1].Expression.ToString());

    private static bool ReadsSettings(SourceFile file) => SettingsReader().IsMatch(file.Path) || file.Syntax.DescendantNodes()
        .OfType<MemberAccessExpressionSyntax>().Any(static member => member.Name.Identifier.ValueText == "Raw"
            && member.Parent is not InvocationExpressionSyntax && Holder().IsMatch(member.Expression.ToString()));

    private static bool IsParser(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Split" } or MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Split" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Parse" or "TryParse" } member => Parsers.Contains(member.Expression.ToString(), StringComparer.Ordinal),
        _ => false,
    };

    [GeneratedRegex(@"\bwork/", RegexOptions.CultureInvariant)]
    private static partial Regex WorkFolder();

    [GeneratedRegex("(OptionsLoader|SettingsLoader|EnvironmentReader|EnvironmentValues|Settings)\\.cs$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingsReader();

    [GeneratedRegex("(application|options|settings|source|values|configuration)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Holder();
}
