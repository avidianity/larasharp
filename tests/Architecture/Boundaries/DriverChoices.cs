using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>
/// Finds code that decides by a driver name that is also an ordinary word, such as <c>array</c>. It counts only where the code compares
/// it with a value whose name says that it holds a driver. The word may also stand in a constant, a list or a dictionary of the same file.
/// </summary>
internal static class DriverChoices
{
    private static readonly string[] Words = ["array", "database", "file", "local", "log", "null", "sync"];
    private static readonly string[] Holders = ["driver", "store", "connection", "disk", "mailer", "transport", "guard", "default", "channel", "queue", "cache"];

    private static readonly string[] Comparisons =
        ["Contains", "ContainsKey", "EndsWith", "Equals", "GetValueOrDefault", "IndexOf", "StartsWith", "TryGetValue"];

    /// <summary>These return the same value in another form, so the value before them counts.</summary>
    private static readonly string[] Forms = ["AsSpan", "Name", "ToLower", "ToLowerInvariant", "ToString", "ToUpper", "ToUpperInvariant", "Trim", "Value"];

    /// <summary>The syntax of a collection and of its elements.</summary>
    private static readonly HashSet<SyntaxKind> Collections =
    [
        SyntaxKind.ArrayCreationExpression, SyntaxKind.ImplicitArrayCreationExpression, SyntaxKind.CollectionExpression, SyntaxKind.ExpressionElement,
        SyntaxKind.ArrayInitializerExpression, SyntaxKind.CollectionInitializerExpression, SyntaxKind.ObjectInitializerExpression,
        SyntaxKind.ComplexElementInitializerExpression, SyntaxKind.SimpleAssignmentExpression, SyntaxKind.ImplicitElementAccess,
        SyntaxKind.BracketedArgumentList, SyntaxKind.Argument,
    ];

    internal static IEnumerable<(SyntaxToken Place, string Word)> Find(SourceFile file)
    {
        var named = FindNamed(file.Syntax);
        var literals = file.Strings().Where(static token => Words.Contains(token.ValueText, StringComparer.Ordinal))
            .Select(static token => (token, token.ValueText));
        var names = file.Syntax.DescendantNodes().OfType<IdentifierNameSyntax>()
            .SelectMany(name => named[name.Identifier.ValueText].Select(word => (name.Identifier, word)));
        return literals.Concat(names).Where(static use => Decides(use.Item1.Parent!)).OrderBy(static use => use.Item1.SpanStart);
    }

    /// <summary>Returns the words that a field, a property or a local variable of the file holds, by its name.</summary>
    private static ILookup<string, string> FindNamed(SyntaxNode root) => root.DescendantNodes()
        .Select(static (string Name, ExpressionSyntax? Value) (node) => node switch
        {
            VariableDeclaratorSyntax variable => (variable.Identifier.ValueText, variable.Initializer?.Value),
            PropertyDeclarationSyntax property => (property.Identifier.ValueText, property.Initializer?.Value ?? property.ExpressionBody?.Expression),
            _ => ("", null),
        })
        .Where(static item => item.Value is not null)
        .SelectMany(static item => ReadWords(item.Value!).Distinct(StringComparer.Ordinal).Select(word => (item.Name, Word: word)))
        .ToLookup(static item => item.Name, static item => item.Word, StringComparer.Ordinal);

    /// <summary>Reads the words of a constant or of the elements of a collection, and not the arguments of a call.</summary>
    private static IEnumerable<string> ReadWords(SyntaxNode value) => value switch
    {
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal => Words.Where(word => word == literal.Token.ValueText),
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } => ReadWords(call.Expression),
        BaseObjectCreationExpressionSyntax creation => creation.Initializer is { } items ? ReadWords(items) : [],
        _ => Collections.Contains(value.Kind()) ? value.ChildNodes().SelectMany(ReadWords) : [],
    };

    /// <summary>Walks up to the nearest comparison and says whether its other side holds a driver.</summary>
    private static bool Decides(SyntaxNode word)
    {
        for (var (from, node) = (word, word.Parent); node is not null; (from, node) = (node, node.Parent))
        {
            if (FindOtherSide(node, from) is { } others)
                return others.Any(Holds);
            if (node is StatementSyntax or MemberDeclarationSyntax or SwitchExpressionArmSyntax)
                return false;
        }
        return false;
    }

    /// <summary>Returns the values that a node compares with its child, or null when the node is no comparison.</summary>
    private static IEnumerable<SyntaxNode>? FindOtherSide(SyntaxNode node, SyntaxNode child) => node switch
    {
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } binary =>
            [binary.Left == child ? binary.Right : binary.Left],
        SubpatternSyntax { ExpressionColon: { } property } => [property.Expression],
        IsPatternExpressionSyntax pattern => [pattern.Expression],
        SwitchExpressionArmSyntax arm when arm.Pattern == child => [((SwitchExpressionSyntax)arm.Parent!).GoverningExpression],
        SwitchLabelSyntax label when child is not WhenClauseSyntax => [((SwitchStatementSyntax)label.Parent!.Parent!).Expression],
        ForEachStatementSyntax loop when loop.Expression == child => [loop.Expression],
        ExpressionSyntax expression => FindLookup(expression, child),
        _ => null,
    };

    /// <summary>A call such as <c>names.Contains(driver)</c> compares too, and so does <c>map[driver]</c>.</summary>
    private static IEnumerable<SyntaxNode>? FindLookup(ExpressionSyntax node, SyntaxNode child) => node switch
    {
        ElementAccessExpressionSyntax lookup when lookup.Expression == child => [lookup.ArgumentList],
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } invocation when Comparisons.Contains(call.Name.Identifier.ValueText, StringComparer.Ordinal) =>
            [call.Expression, invocation.ArgumentList],
        _ => null,
    };

    /// <summary>The last name counts, so <c>options.Cache.Store</c> holds a driver and <c>options.Disk.Kind</c> does not.</summary>
    private static bool Holds(SyntaxNode value) => value switch
    {
        LiteralExpressionSyntax literal => IsHolder(literal.Token.ValueText),
        SimpleNameSyntax name => IsHolder(name.Identifier.ValueText),
        MemberAccessExpressionSyntax member => IsForm(member.Name) ? Holds(member.Expression) : Holds(member.Name),
        MemberBindingExpressionSyntax member => Holds(member.Name),
        ConditionalAccessExpressionSyntax access => Holds(access.WhenNotNull) || (ChangesOnlyTheForm(access.WhenNotNull) && Holds(access.Expression)),
        _ => value.ChildNodes().Any(Holds),
    };

    private static bool ChangesOnlyTheForm(ExpressionSyntax access) => access switch
    {
        InvocationExpressionSyntax call => ChangesOnlyTheForm(call.Expression),
        MemberBindingExpressionSyntax member => IsForm(member.Name),
        _ => false,
    };

    private static bool IsForm(SimpleNameSyntax name) => Forms.Contains(name.Identifier.ValueText, StringComparer.Ordinal);

    /// <summary>A <c>storeName</c> holds a driver as much as a <c>store</c>.</summary>
    private static bool IsHolder(string name)
    {
        var plain = name.EndsWith("Name", StringComparison.Ordinal) ? name[..^"Name".Length] : name;
        return Holders.Any(holder => plain.EndsWith(holder, StringComparison.OrdinalIgnoreCase));
    }
}
