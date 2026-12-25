using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Says which members make a contract more than a description of data or of a service.</summary>
internal static class PlainMembers
{
    /// <summary>
    /// Returns what is wrong with a member, or null. An interface may have a default implementation, because that lets it grow without
    /// breaking the drivers of others.
    /// </summary>
    internal static string? FindProblem(MemberDeclarationSyntax member, bool isInterface) => member switch
    {
        BaseTypeDeclarationSyntax type => $"has the nested type {type.Identifier.ValueText}",
        DelegateDeclarationSyntax type => $"has the nested type {type.Identifier.ValueText}",
        OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax => "has an operator",
        ConstructorDeclarationSyntax constructor => IsPlain(constructor) ? null : "has a constructor with logic",
        BaseFieldDeclarationSyntax field => Judge(field),
        _ => isInterface ? JudgeInInterface(member) : JudgeInRecord(member),
    };

    private static string? Judge(BaseFieldDeclarationSyntax field) =>
        field.Modifiers.Any(SyntaxKind.ConstKeyword) ? null : $"has the field {field.Declaration.Variables[0].Identifier.ValueText}";

    private static bool IsStaticWithBody(MethodDeclarationSyntax method) => IsStatic(method) && (method.Body is not null || method.ExpressionBody is not null);

    private static string? JudgeInInterface(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax method when IsStaticWithBody(method) => $"has the method {method.Identifier.ValueText}",
        PropertyDeclarationSyntax property when IsStatic(property) && HasLogic(property) => $"has the static property {property.Identifier.ValueText}",
        _ => null,
    };

    private static string? JudgeInRecord(MemberDeclarationSyntax member) => member switch
    {
        IndexerDeclarationSyntax => "has an indexer",
        EventDeclarationSyntax item => $"has the event {item.Identifier.ValueText} with logic",
        MethodDeclarationSyntax method => $"has the method {method.Identifier.ValueText}",
        PropertyDeclarationSyntax property when IsStatic(property) => $"has the static property {property.Identifier.ValueText}",
        PropertyDeclarationSyntax property when HasLogic(property) => $"has the property {property.Identifier.ValueText} with logic",
        _ => null,
    };

    private static bool IsStatic(MemberDeclarationSyntax member) => member.Modifiers.Any(SyntaxKind.StaticKeyword);

    /// <summary>A call or a new object in the initial value is logic too. The value of another member and a collection expression are not.</summary>
    private static bool HasLogic(PropertyDeclarationSyntax property) => property.ExpressionBody is not null
        || property.AccessorList?.Accessors.Any(static accessor => accessor.Body is not null || accessor.ExpressionBody is not null) == true
        || property.Initializer?.DescendantNodes().Any(static node => node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax) == true;

    /// <summary>A plain constructor only copies its parameters.</summary>
    private static bool IsPlain(ConstructorDeclarationSyntax constructor) =>
        (constructor.Body?.Statements.All(static statement => statement is ExpressionStatementSyntax { Expression: { } copy } && IsCopy(copy))
            ?? IsCopy(constructor.ExpressionBody!.Expression))
        && constructor.Initializer?.DescendantNodes().OfType<InvocationExpressionSyntax>().Any() != true;

    private static bool IsCopy(ExpressionSyntax expression) =>
        expression is AssignmentExpressionSyntax { Right: IdentifierNameSyntax or LiteralExpressionSyntax or TupleExpressionSyntax };
}
