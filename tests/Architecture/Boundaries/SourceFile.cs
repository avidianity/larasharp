using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>A parsed C# file.</summary>
internal sealed record SourceFile(string Path, CompilationUnitSyntax Syntax)
{
    /// <summary>The symbols of the SDK are defined, so that code inside such a condition is not invisible.</summary>
    private static readonly CSharpParseOptions Options = new(LanguageVersion.Preview, DocumentationMode.None, preprocessorSymbols:
        ["NET", "NET11_0", .. Enumerable.Range(5, 7).Select(static version => $"NET{version}_0_OR_GREATER")]);

    /// <summary>Lazy, because the threads that parse would wait forever for a static initializer that waits for them.</summary>
    private static readonly Lazy<IReadOnlyList<SourceFile>> Parsed = new(static () => Parse("framework"));

    /// <summary>All files of the framework packages.</summary>
    internal static IReadOnlyList<SourceFile> Framework => Parsed.Value;

    /// <summary>The folder of the file below <c>framework/</c>, such as <c>Cache.Redis</c>.</summary>
    internal string Package => Path.Split('/')[1];

    internal IEnumerable<BaseTypeDeclarationSyntax> TopLevelTypes => Syntax.DescendantNodes(static node =>
        node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<BaseTypeDeclarationSyntax>();

    internal static IReadOnlyList<SourceFile> Parse(string folder) =>
    [
        .. Repository.Files(folder, ".cs").AsParallel().AsOrdered().Select(static path =>
            ParseText(path, Repository.Read(path))),
    ];

    /// <summary>Fails on an error, because the parser drops what it does not understand and the rules would not see it.</summary>
    internal static SourceFile ParseText(string path, string text)
    {
        var syntax = SyntaxFactory.ParseCompilationUnit(text, options: Options);
        if (syntax.GetDiagnostics().FirstOrDefault(static problem => problem.Severity == DiagnosticSeverity.Error) is { } error)
            Assert.Fail($"The boundary tests cannot read {path}: {error}. When the code compiles, the Microsoft.CodeAnalysis.CSharp version in "
                + "tests/Architecture/Larasharp.Tests.Architecture.csproj is older than the compiler of the SDK. Raise it.");
        return new(path, syntax);
    }

    /// <summary>Returns the names that the code of the file declares or uses, without namespaces. The rules for references cover those.</summary>
    internal IEnumerable<SyntaxToken> Identifiers() => Syntax
        .DescendantTokens(static node => node is not (UsingDirectiveSyntax or QualifiedNameSyntax { Parent: BaseNamespaceDeclarationSyntax }))
        .Where(static token => token.IsKind(SyntaxKind.IdentifierToken));

    internal string Locate(SyntaxToken token) => Locate(token.SpanStart);

    internal Violation Report(SyntaxNode node, string problem) => new($"{Path} | {problem}", Locate(node.SpanStart));

    internal Violation Report(SyntaxToken token, string problem) =>
        new($"{Path} | {NameMember(token.Parent)} | {problem}", Locate(token.SpanStart));

    /// <summary>Returns the text of every string in the file, but not the reason of a suppressed warning.</summary>
    internal IEnumerable<SyntaxToken> Strings() => Syntax
        .DescendantTokens(static node => node is not AttributeSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "SuppressMessage" } })
        .Where(static token => token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.InterpolatedStringTextToken
            or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
            or SyntaxKind.Utf8StringLiteralToken or SyntaxKind.Utf8SingleLineRawStringLiteralToken
            or SyntaxKind.Utf8MultiLineRawStringLiteralToken);

    /// <summary>Names the member around a node, so that an entry of a list survives a change of the line number.</summary>
    private static string NameMember(SyntaxNode? node) => node?.FirstAncestorOrSelf<MemberDeclarationSyntax>() switch
    {
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        BaseFieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.ValueText,
        BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
        ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
        { } member => member.Kind().ToString(),
        null => "file",
    };

    private string Locate(int position)
    {
        var line = Syntax.SyntaxTree.GetLineSpan(new(position, 0)).StartLinePosition.Line + 1;
        return $"{Path}:{line}";
    }
}
