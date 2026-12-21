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
        if (!IsPartialChain(declaration))
            return DiagnosticSpec(symbol, hintName, "LSDB001", $"Type '{symbol.Name}' and any enclosing types must be declared partial to use [SqlRow].");

        var members = CollectMembers(symbol);
        if (members.IsEmpty)
            return DiagnosticSpec(symbol, hintName, "LSDB002", $"Type '{symbol.Name}' has no mappable constructor parameters or settable properties for [SqlRow].");

        var ns = symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString();
        return new SqlRowSpec(ns, ContainingHeaders(declaration), TypeKeyword(declaration), symbol.Name, hintName, members, null, null);
    }

    private static SqlRowSpec DiagnosticSpec(INamedTypeSymbol symbol, string hintName, string id, string message) =>
        new(null, ImmutableArray<string>.Empty, "", symbol.Name, hintName, ImmutableArray<SqlRowMember>.Empty, id, message);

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
            headers.Push($"partial {TypeKeyword(parent)} {parent.Identifier.Text}");
        return [.. headers];
    }

    private static string TypeKeyword(TypeDeclarationSyntax declaration) => declaration switch
    {
        RecordDeclarationSyntax record when record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => "record struct",
        RecordDeclarationSyntax => "record",
        StructDeclarationSyntax => "struct",
        _ => "class",
    };

    private static ImmutableArray<SqlRowMember> CollectMembers(INamedTypeSymbol symbol)
    {
        var builder = ImmutableArray.CreateBuilder<SqlRowMember>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var properties = symbol.GetMembers().OfType<IPropertySymbol>()
            .Where(property => !property.IsStatic && !property.IsIndexer)
            .ToArray();

        AddConstructorMembers(symbol, properties, builder, covered);
        AddPropertyMembers(properties, builder, covered);
        return builder.ToImmutable();
    }

    private static void AddConstructorMembers(
        INamedTypeSymbol symbol,
        IPropertySymbol[] properties,
        ImmutableArray<SqlRowMember>.Builder builder,
        HashSet<string> covered)
    {
        var ctor = SelectConstructor(symbol);
        if (ctor is null)
            return;
        var byName = properties.ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in ctor.Parameters)
        {
            byName.TryGetValue(parameter.Name, out var property);
            var column = ReadColumnName(parameter.GetAttributes()) ?? ReadColumnName(property?.GetAttributes()) ?? ToSnakeCase(parameter.Name);
            builder.Add(BuildMember(parameter.Name, column, parameter.Type, isConstructorParameter: true));
            covered.Add(parameter.Name);
        }
    }

    private static void AddPropertyMembers(
        IPropertySymbol[] properties,
        ImmutableArray<SqlRowMember>.Builder builder,
        HashSet<string> covered)
    {
        foreach (var property in properties)
        {
            if (property.IsImplicitlyDeclared || covered.Contains(property.Name))
                continue;
            if (property.SetMethod is null || property.SetMethod.DeclaredAccessibility != Accessibility.Public)
                continue;
            var column = ReadColumnName(property.GetAttributes()) ?? ToSnakeCase(property.Name);
            builder.Add(BuildMember(property.Name, column, property.Type, isConstructorParameter: false));
        }
    }

    private static IMethodSymbol? SelectConstructor(INamedTypeSymbol symbol)
    {
        var candidates = symbol.InstanceConstructors
            .Where(ctor => !ctor.IsImplicitlyDeclared && ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length > 0)
            .Where(ctor => !(symbol.IsRecord && ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, symbol)))
            .OrderByDescending(ctor => ctor.Parameters.Length)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static SqlRowMember BuildMember(string name, string columnName, ITypeSymbol type, bool isConstructorParameter)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            var inner = named.TypeArguments[0];
            return new(name, columnName, inner.ToDisplayString(TypeFormat), isValueType: true, isNullable: true, isConstructorParameter);
        }

        var isValueType = type.IsValueType;
        var isNullable = !isValueType && type.NullableAnnotation == NullableAnnotation.Annotated;
        var clean = isNullable ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : type;
        return new(name, columnName, clean.ToDisplayString(TypeFormat), isValueType, isNullable, isConstructorParameter);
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
        var raw = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", "")
            .Replace('.', '_')
            .Replace('+', '_');
        return raw + ".SqlRow.g.cs";
    }
}
