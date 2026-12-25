using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class ConfigurationTests
{
    /// <summary>The settings of the application itself. Everything else belongs to a package.</summary>
    private static readonly string[] OwnSettings = ["APP_", "LARASHARP_", "MAINTENANCE_"];

    /// <summary>Parts of the names of secrets, which the masking looks for. They are no settings.</summary>
    private static readonly string[] SecretWords = ["API_KEY", "CONNECTION_STRING", "PRIVATE_KEY", "WEBHOOK_URL"];

    private static SourceFile[] Files => [.. SourceFile.Framework.Where(static file => file.Package == "Configuration")];

    [Fact]
    public void ConfigurationKnowsNoSettingOfAPackage() => KnownViolations.Check("configuration-settings",
        "Configuration holds the environment and the settings of the application itself, and each package reads its own settings.",
        "read the setting in the settings record of the package that uses it.",
        from file in Files
        where file.Path != DriverNames.PackageTable
        from text in file.Strings()
        from name in Setting().Matches(text.ValueText).Select(static match => match.Value)
            .Where(static name => !SecretWords.Contains(name, StringComparer.Ordinal) && !OwnSettings.Any(own => name.StartsWith(own, StringComparison.Ordinal)))
            .Concat(ConfigKey().Matches(text.ValueText).Select(static match => match.Value))
        select file.Report(text, name));

    [Fact]
    public void ConfigurationHasNoSettingsTypeOfAPackage() => KnownViolations.Check("configuration-types",
        "Configuration has no type for the settings of another package.",
        "move the type into the package whose settings it holds.",
        from file in Files
        from type in file.TopLevelTypes
        where SettingsType().IsMatch(type.Identifier.ValueText)
        select file.Report((BaseTypeDeclarationSyntax)type, type.Identifier.ValueText));

    [GeneratedRegex(@"\b[A-Z][A-Z0-9]*(_[A-Z0-9]+)+\b", RegexOptions.CultureInvariant)]
    private static partial Regex Setting();

    /// <summary>A key of the configuration repository, such as <c>cache.stores.redis</c>. The keys of the application start with <c>app</c>, and a host is no key.</summary>
    [GeneratedRegex(@"^(?!app\.|larasharp\.)[a-z_]+(\.[a-z0-9_]+)+(?<!\.com)$", RegexOptions.CultureInvariant)]
    private static partial Regex ConfigKey();

    /// <summary><c>AppOptions</c> stays, and <c>ApplicationOptions</c> goes away because it holds the options of every package. <c>ISettings</c> is the contract that the settings of each package implement.</summary>
    [GeneratedRegex("^(?!(App(Options|Settings)|ISettings)$)(.*(Options|OptionsBuilder|Settings|EnvironmentReader|EnvironmentValues|RepositorySeeder))$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingsType();
}
