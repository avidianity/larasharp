using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class UnusedSettingsTests
{
    private static readonly SourceFile[] Readers =
        [.. SourceFile.Framework, .. new[] { "app", "bootstrap", "config", "routes" }.SelectMany(SourceFile.Parse)];

    /// <summary>Compares names only, so a property whose name is read anywhere else counts as read. A computed property is not a setting.</summary>
    [Fact]
    public void EverySettingHasAReader()
    {
        var reads = Readers.SelectMany(static file => Reads(file.Syntax).Select(name => (Name: name, file.Path)))
            .ToLookup(static read => read.Name, static read => read.Path, StringComparer.Ordinal);
        KnownViolations.Check("unused-settings",
            "code outside the settings type reads each public setting, because a setting without effect misleads the user.",
            "delete the property, or use it.",
            from file in SourceFile.Framework
            from type in file.TopLevelTypes.OfType<TypeDeclarationSyntax>()
            where type.Identifier.ValueText.EndsWith("Options", StringComparison.Ordinal) || type.Identifier.ValueText.EndsWith("Settings", StringComparison.Ordinal)
            from name in Properties(type)
            where reads[name].All(path => path == file.Path)
            select file.Report(type, $"{type.Identifier.ValueText}.{name}"));
    }

    private static IEnumerable<string> Properties(TypeDeclarationSyntax type) => type.Members.OfType<PropertyDeclarationSyntax>()
        .Where(static property => property.Modifiers.Any(SyntaxKind.PublicKeyword) && !property.Modifiers.Any(SyntaxKind.StaticKeyword)
            && property.ExpressionBody is null)
        .Select(static property => property.Identifier.ValueText)
        .Concat(type is RecordDeclarationSyntax { ParameterList: { } list } ? list.Parameters.Select(static parameter => parameter.Identifier.ValueText) : [])
        .Distinct(StringComparer.Ordinal);

    /// <summary>Returns the members that code reads. An assignment, also in an initializer or a <c>with</c>, is not a read.</summary>
    private static IEnumerable<string> Reads(SyntaxNode root) => root.DescendantNodes().Select(static node => node switch
    {
        MemberAccessExpressionSyntax member when member.Parent is not AssignmentExpressionSyntax assignment || assignment.Left != member
            || !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) => member.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax member => member.Name.Identifier.ValueText,
        NameColonSyntax { Parent: SubpatternSyntax } pattern => pattern.Name.Identifier.ValueText,
        _ => null,
    }).OfType<string>();
}
