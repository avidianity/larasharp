using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Framework.Database.Generators;

/// <summary>Incremental Roslyn source generator that emits reflection-free <c>ISqlRow&lt;T&gt;</c> implementations.</summary>
[Generator]
public sealed class SqlRowGenerator : IIncrementalGenerator
{
    private const string SqlRowMetadataName = "Larasharp.Framework.Database.Contracts.SqlRowAttribute";

    private static readonly DiagnosticDescriptor NonPartialError = new(
        "LSDB001",
        "SqlRow type must be partial",
        "{0}",
        "Larasharp.Database",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoMembersError = new(
        "LSDB002",
        "SqlRow type has no mappable members",
        "{0}",
        "Larasharp.Database",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor AmbiguousConstructorsError = new(
        "LSDB003",
        "SqlRow type has ambiguous constructors",
        "{0}",
        "Larasharp.Database",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var specs = context.SyntaxProvider.ForAttributeWithMetadataName(
            SqlRowMetadataName,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (attributeContext, _) => SqlRowParser.Parse(attributeContext))
            .Where(static spec => spec is not null);

        context.RegisterSourceOutput(specs, static (productionContext, spec) =>
        {
            if (spec is null)
                return;
            if (spec.DiagnosticId is not null)
            {
                var descriptor = spec.DiagnosticId switch
                {
                    "LSDB001" => NonPartialError,
                    "LSDB003" => AmbiguousConstructorsError,
                    _ => NoMembersError,
                };
                productionContext.ReportDiagnostic(Diagnostic.Create(descriptor, spec.DiagnosticLocation ?? Location.None, spec.DiagnosticMessage));
                return;
            }
            productionContext.AddSource(spec.HintName, SqlRowEmitter.Emit(spec));
        });
    }
}
