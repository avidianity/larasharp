using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class ConfigurationTests
{
    /// <summary>The settings of the application itself. Everything else belongs to a package.</summary>
    private static readonly string[] OwnSettings =
    [
        "LARASHARP_ENV_ENCRYPTION_KEY", "APP_NAME", "APP_ENV", "APP_DEBUG", "APP_INSTANCE", "APP_MULTI_SERVER", "APP_URL",
        "APP_TIMEZONE", "APP_LOCALE", "APP_FALLBACK_LOCALE", "MAINTENANCE_DRIVER",
    ];

    /// <summary>Parts of the names of secrets, which the masking looks for. They are no settings.</summary>
    private static readonly string[] SecretWords = ["API_KEY", "CONNECTION_STRING", "PRIVATE_KEY", "WEBHOOK_URL"];

    private static SourceFile[] Files => [.. SourceFile.Framework.Where(static file => file.Package == "Configuration")];

    [Fact]
    public void ContainerReadsGoThroughSettingsServices()
    {
        var bypasses = from file in SourceFile.Framework
                       where file.Package != "Configuration"
                       from call in file.Syntax.DescendantNodes().OfType<GenericNameSyntax>()
                       where call.Identifier.ValueText is "GetService" or "GetRequiredService" or "GetServices"
                           && call.TypeArgumentList.Arguments.Any(static argument => argument.ToString() == "SettingsStore")
                       select file.Path;
        Assert.Empty(bypasses);

        // The host supplies its own store to bootstrap and to the signed URL factory.
        var injected = from file in SourceFile.Framework
                       where file.Package != "Configuration"
                       from parameter in file.Syntax.DescendantNodes().OfType<ParameterSyntax>()
                       where parameter.Parent?.Parent is ClassDeclarationSyntax or ConstructorDeclarationSyntax
                           && parameter.Type?.ToString().TrimEnd('?') == "SettingsStore"
                           && !file.Path.EndsWith("/BootstrapServiceProvider.cs", StringComparison.Ordinal)
                           && !file.Path.EndsWith("/SignedUrlGenerator.cs", StringComparison.Ordinal)
                       select file.Path;
        Assert.Empty(injected);
    }

    [Fact]
    public void ConfigurationKnowsNoSettingOfAPackage() => KnownViolations.Check("configuration-settings",
        "Configuration holds the environment and the settings of the application itself, and each package reads its own settings.",
        "read the setting in the settings record of the package that uses it.",
        from file in Files
        where file.Path != DriverNames.PackageTable
        from text in file.Strings()
        from name in Setting().Matches(text.ValueText).Select(static match => match.Value)
            .Where(static name => !SecretWords.Contains(name, StringComparer.Ordinal) && !OwnSettings.Contains(name, StringComparer.Ordinal))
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

    [GeneratedRegex("^(?!(App(Options|Settings)|ISettings)$)(.*(Options|OptionsBuilder|Settings|EnvironmentReader|EnvironmentValues|RepositorySeeder))$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingsType();
}
