using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Problems that the cleanup removes once, and that must not come back.</summary>
public sealed partial class LeftoverTests
{
    private const string Host = "framework/Bootstrap/ApplicationHost.cs";

    private static readonly Lazy<SettingReaders> Readers = new(static () => new(SourceFile.Framework));

    [Fact]
    public void EachKeyHasOneReader() => KnownViolations.Check("setting-names",
        "one reader owns each environment key, even within a package.",
        "reuse the setting or extract a common reader.", Readers.Value.Duplicates());

    [Fact]
    public void OnlyEnvParsesASetting() => KnownViolations.Check("raw-settings",
        "readers use Env for primitive conversions.",
        "use a typed getter and keep domain validation in the package.", Readers.Value.Parsing);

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
        from file in SourceFile.Framework.Concat(SourceFile.ParseApplication())
        where file.Path != Host
        from method in file.Syntax.DescendantNodes().OfType<MethodDeclarationSyntax>()
        where method.Identifier.ValueText == "ConfigureHttp"
            && method.ParameterList.Parameters.Any(static parameter => parameter.Type?.ToString() == "HttpOptions")
        select file.Report(method.Identifier, "HttpOptions"));

    [GeneratedRegex(@"\bwork/", RegexOptions.CultureInvariant)]
    private static partial Regex WorkFolder();
}
