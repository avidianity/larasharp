using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Immutable;
using System.Text;

namespace Larasharp.Framework.Database.Generators;

internal static class SqlRowParser
{
    private const string SqlColumnMetadataName = "Larasharp.Framework.Database.Contracts.SqlColumnAttribute";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    internal static SqlRowSpec? Parse(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not INamedTypeSymbol symbol || context.TargetNode is not TypeDeclarationSyntax declaration)
            return null;

        var hintName = BuildHintName(symbol);
        var location = CreateExternalLocation(declaration.Identifier.GetLocation());
        if (!IsPartialChain(declaration))
            return DiagnosticSpec(symbol, hintName, "LSDB001", $"Type '{symbol.Name}' and any enclosing types must be declared partial to use [SqlRow].", location);

        var (ctor, ambiguous) = SelectConstructor(symbol);
        if (ambiguous)
            return DiagnosticSpec(symbol, hintName, "LSDB003", $"Type '{symbol.Name}' has multiple public parameterized constructors; keep a single public parameterized constructor for [SqlRow].", location);

        var members = CollectMembers(symbol, ctor);
        if (members.IsEmpty)
            return DiagnosticSpec(symbol, hintName, "LSDB002", $"Type '{symbol.Name}' has no mappable constructor parameters or settable properties for [SqlRow].", location);

        var ns = symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString();
        var typeName = declaration.Identifier.Text + (declaration.TypeParameterList?.ToString() ?? "");
        return new SqlRowSpec(ns, ContainingHeaders(declaration), TypeKeyword(declaration), typeName, hintName, members, null, null);
    }

    private static Location CreateExternalLocation(Location location)
    {
        var lineSpan = location.GetLineSpan();
        return Location.Create(lineSpan.Path, location.SourceSpan, lineSpan.Span);
    }

    private static SqlRowSpec DiagnosticSpec(INamedTypeSymbol symbol, string hintName, string id, string message, Location location) =>
        new(null, ImmutableArray<string>.Empty, "", symbol.Name, hintName, ImmutableArray<SqlRowMember>.Empty, id, message, location);

    private static bool IsPartialChain(TypeDeclarationSyntax declaration)
    {
        for (SyntaxNode? current = declaration; current is TypeDeclarationSyntax type; current = current.Parent)
        {
            if (!type.Modifiers.Any(SyntaxKind.PartialKeyword))
                return false;
        }
        return true;
    }

    private static ImmutableArray<string> ContainingHeaders(TypeDeclarationSyntax declaration)
    {
        var headers = new Stack<string>();
        for (SyntaxNode? current = declaration.Parent; current is TypeDeclarationSyntax parent; current = parent.Parent)
            headers.Push($"partial {TypeKeyword(parent)} {parent.Identifier.Text}{parent.TypeParameterList}");
        return [.. headers];
    }

    private static string TypeKeyword(TypeDeclarationSyntax declaration) => declaration switch
    {
        RecordDeclarationSyntax record when record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => "record struct",
        RecordDeclarationSyntax => "record",
        StructDeclarationSyntax => "struct",
        _ => "class",
    };

    private static ImmutableArray<SqlRowMember> CollectMembers(INamedTypeSymbol symbol, IMethodSymbol? ctor)
    {
        var builder = ImmutableArray.CreateBuilder<SqlRowMember>();
        var covered = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var properties = CollectProperties(symbol);

        AddConstructorMembers(ctor, properties, builder, covered);
        AddPropertyMembers(properties, builder, covered);
        return builder.ToImmutable();
    }

    private static IPropertySymbol[] CollectProperties(INamedTypeSymbol symbol)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var properties = new List<IPropertySymbol>();
        for (var current = symbol; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (!property.IsStatic && !property.IsIndexer && seen.Add(property.Name))
                    properties.Add(property);
            }
        }
        return [.. properties];
    }

    private static void AddConstructorMembers(
        IMethodSymbol? ctor,
        IPropertySymbol[] properties,
        ImmutableArray<SqlRowMember>.Builder builder,
        HashSet<IPropertySymbol> covered)
    {
        if (ctor is null)
            return;
        var byExact = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        var byIgnoreCase = new Dictionary<string, IPropertySymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in properties)
        {
            if (!byExact.ContainsKey(property.Name))
                byExact[property.Name] = property;
            if (!byIgnoreCase.ContainsKey(property.Name))
                byIgnoreCase[property.Name] = property;
        }

        foreach (var parameter in ctor.Parameters)
        {
            if (!byExact.TryGetValue(parameter.Name, out var property))
                byIgnoreCase.TryGetValue(parameter.Name, out property);
            var column = ReadColumnName(parameter.GetAttributes()) ?? ReadColumnName(property?.GetAttributes()) ?? ToSnakeCase(parameter.Name);
            builder.Add(BuildMember(parameter.Name, column, parameter.Type, isConstructorParameter: true));
            if (property is not null)
                covered.Add(property);
        }
    }

    private static void AddPropertyMembers(
        IPropertySymbol[] properties,
        ImmutableArray<SqlRowMember>.Builder builder,
        HashSet<IPropertySymbol> covered)
    {
        foreach (var property in properties)
        {
            if (property.IsImplicitlyDeclared || covered.Contains(property))
                continue;
            if (property.SetMethod is null || property.SetMethod.DeclaredAccessibility != Accessibility.Public)
                continue;
            var column = ReadColumnName(property.GetAttributes()) ?? ToSnakeCase(property.Name);
            builder.Add(BuildMember(property.Name, column, property.Type, isConstructorParameter: false));
        }
    }

    private static (IMethodSymbol? Constructor, bool Ambiguous) SelectConstructor(INamedTypeSymbol symbol)
    {
        var candidates = symbol.InstanceConstructors
            .Where(ctor => !ctor.IsImplicitlyDeclared && ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length > 0)
            .Where(ctor => !(symbol.IsRecord && ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, symbol)))
            .ToArray();
        return candidates.Length switch
        {
            0 => (null, false),
            1 => (candidates[0], false),
            _ => (null, true),
        };
    }

    private static SqlRowMember BuildMember(string name, string columnName, ITypeSymbol type, bool isConstructorParameter)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            var inner = named.TypeArguments[0];
            return new(name, columnName, inner.ToDisplayString(TypeFormat), isValueType: true, isNullable: true, isConstructorParameter, isTypeParameter: inner is ITypeParameterSymbol);
        }

        var isValueType = type.IsValueType;
        var isTypeParameter = type is ITypeParameterSymbol;
        var isUnconstrainedTypeParameter = type is ITypeParameterSymbol tp && !tp.HasReferenceTypeConstraint && !tp.HasValueTypeConstraint;
        var isNullable = !isValueType && type.NullableAnnotation == NullableAnnotation.Annotated;
        var clean = isNullable ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : type;
        return new(name, columnName, clean.ToDisplayString(TypeFormat), isValueType, isNullable, isConstructorParameter, isUnconstrainedTypeParameter, isTypeParameter);
    }

    private static string? ReadColumnName(ImmutableArray<AttributeData>? attributes)
    {
        if (attributes is null)
            return null;
        foreach (var attribute in attributes.Value)
        {
            if (attribute.AttributeClass?.ToDisplayString() == SqlColumnMetadataName
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is string name
                && !string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }
        return null;
    }

    internal static string ToSnakeCase(string name)
    {
        var result = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var current = name[i];
            if (char.IsUpper(current))
            {
                var hasBoundary = i > 0 && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])));
                if (hasBoundary && result[result.Length - 1] != '_')
                    result.Append('_');
                result.Append(char.ToLowerInvariant(current));
            }
            else
            {
                result.Append(current);
            }
        }
        return result.ToString();
    }

    private static string BuildHintName(INamedTypeSymbol symbol)
    {
        var parts = new Stack<string>();
        for (INamedTypeSymbol? current = symbol; current is not null; current = current.ContainingType)
            parts.Push(current.MetadataName.Replace('`', '_'));
        if (!symbol.ContainingNamespace.IsGlobalNamespace)
        {
            var segments = symbol.ContainingNamespace.ToDisplayString().Split('.');
            for (var i = segments.Length - 1; i >= 0; i--)
                parts.Push(segments[i]);
        }
        return string.Join("_", parts) + ".SqlRow.g.cs";
    }
}
