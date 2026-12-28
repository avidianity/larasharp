using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Framework.Foundation.Generators;

/// <summary>Writes the list of the providers of all installed packages into the class with <c>[PackageList]</c>.</summary>
[Generator]
public sealed class PackageListGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor UnsupportedClass = new(
        "LSFD001",
        "Package list class cannot receive the list",
        "The class '{0}' with [PackageList] must be a top-level class without type parameters",
        "Larasharp.Foundation",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor HiddenProvider = new(
        "LSFD002",
        "Package provider is not accessible",
        "The provider '{0}' of an installed package is not public, so the application cannot create it",
        "Larasharp.Foundation",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Larasharp.Framework.Foundation.PackageListAttribute",
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (attributeContext, _) => PackageListClass.Of(
                (INamedTypeSymbol)attributeContext.TargetSymbol, (TypeDeclarationSyntax)attributeContext.TargetNode));

        // The whole list is one string, so an edit that changes no package keeps the cached output.
        var providers = context.CompilationProvider.Select(static (compilation, token) =>
            string.Join("\n", InstalledPackages.Providers(compilation, token)));

        var discovered = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is TypeDeclarationSyntax { BaseList: not null },
            static (syntax, token) => DiscoveredType(syntax, token))
            .Where(static name => name is not null)
            .Collect()
            .Select(static (names, _) => string.Join("\n", names.Distinct(StringComparer.Ordinal).OrderBy(static name => name, StringComparer.Ordinal)));

        context.RegisterSourceOutput(classes.Combine(providers).Combine(discovered), static (production, input) =>
            Write(production, input.Left.Left, input.Right, input.Left.Right.Split(['\n'], StringSplitOptions.RemoveEmptyEntries)));
    }

    private static string? DiscoveredType(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        var compilation = syntax.SemanticModel.Compilation;
        if (syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, token) is not INamedTypeSymbol
            { TypeKind: TypeKind.Class, IsAbstract: false, IsGenericType: false, IsFileLocal: false } type
            || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            return null;

        return type.AllInterfaces.Any(static contract => contract.ToDisplayString() is
            "Larasharp.Framework.Foundation.Contracts.IServiceProviderModule" or
            "Larasharp.Framework.Console.Contracts.ICommand" or
            "Larasharp.Framework.Database.Contracts.ISeeder")
            ? type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            : null;
    }

    private static void Write(SourceProductionContext production, PackageListClass target, string discovered, string[] providers)
    {
        if (target.Unsupported is { } position)
        {
            production.ReportDiagnostic(Diagnostic.Create(UnsupportedClass, position.ToLocation(), target.Name));
            return;
        }
        foreach (var hidden in providers.Where(static provider => provider.StartsWith(InstalledPackages.HiddenPrefix, StringComparison.Ordinal)))
            production.ReportDiagnostic(Diagnostic.Create(HiddenProvider, Location.None, hidden.Substring(InstalledPackages.HiddenPrefix.Length)));

        production.AddSource(target.HintName, target.Source(discovered.Split(['\n'], StringSplitOptions.RemoveEmptyEntries), providers.Where(static provider =>
            !provider.StartsWith(InstalledPackages.HiddenPrefix, StringComparison.Ordinal))));
    }
}
