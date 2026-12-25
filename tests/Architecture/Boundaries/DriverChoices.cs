using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>
/// Finds code that decides by a driver name that is also an ordinary word, such as <c>array</c>. It counts only where the code compares
/// it with a value whose name says that it holds a driver.
/// </summary>
internal static class DriverChoices
{
    private static readonly string[] Words = ["array", "database", "file", "local", "log", "null", "sync"];
    private static readonly string[] Holders = ["driver", "store", "connection", "disk", "mailer", "transport", "guard", "default", "channel"];

    internal static bool IsChoice(SyntaxToken token) =>
        Words.Contains(token.ValueText, StringComparer.Ordinal) && FindCompared(token.Parent!) is { } compared && HoldsADriver(compared);

    private static SyntaxNode? FindCompared(SyntaxNode literal) => literal.Ancestors().Select<SyntaxNode, SyntaxNode?>(node => node switch
    {
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } binary =>
            binary.Left == literal ? binary.Right : binary.Left,
        IsPatternExpressionSyntax pattern => pattern.Expression,
        SwitchExpressionSyntax choice when IsPatternOf(literal) => choice.GoverningExpression,
        SwitchStatementSyntax choice when literal.Parent is CaseSwitchLabelSyntax => choice.Expression,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Equals" } } call => call.ArgumentList,
        ForEachStatementSyntax loop when loop.Expression.Contains(literal) => loop.Expression,
        _ => null,
    }).FirstOrDefault(static node => node is not null);

    private static bool IsPatternOf(SyntaxNode literal) =>
        literal.Ancestors().TakeWhile(static node => node is not SwitchExpressionArmSyntax).OfType<PatternSyntax>().Any();

    /// <summary>The last name counts, so <c>options.Cache.Store</c> holds a driver and <c>store.Name.Length</c> does not.</summary>
    private static bool HoldsADriver(SyntaxNode compared) => compared.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
        .Select(static name => name.Identifier.ValueText)
        .Any(static name => Holders.Any(holder => name.EndsWith(holder, StringComparison.OrdinalIgnoreCase)));
}
