using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class ContractsTests
{
    [Fact]
    public void RejectsComputedValues()
    {
        const string Source = "public sealed record Probe { public Guid Id { get; } = DateTime.UtcNow.Ticks > 0 ? Guid.Empty : default; }";
        var token = TestContext.Current.CancellationToken;
        var syntax = CSharpSyntaxTree.ParseText(Source, cancellationToken: token).GetRoot(token);
        Assert.NotEmpty(Judge(syntax.DescendantNodes().OfType<RecordDeclarationSyntax>().Single()));
    }

    [Fact]
    public void ContractsHoldOnlyInterfacesAndTheirPlainTypes() => KnownViolations.Check("contracts",
        "a Contracts namespace holds interfaces, and the plain records and enums in their signatures: no class, attribute, delegate, extension method or behaviour.",
        "move the type to the root of its package, or move the behaviour into the package that uses it.",
        SourceFile.Framework.Where(IsContract).GroupBy(static file => file.Package, StringComparer.Ordinal).SelectMany(Find));

    private static bool IsContract(SourceFile file) => file.Syntax.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>()
        .Any(static space => space.Name.ToString().Split('.').Contains("Contracts", StringComparer.Ordinal));

    private static IEnumerable<Violation> Find(IEnumerable<SourceFile> files)
    {
        var types = files.SelectMany(static file => file.TopLevelTypes.Select(type => (File: file, Type: type))).ToArray();
        return (from item in types
                from problem in Judge(item.Type)
                select item.File.Report(item.Type, $"{item.Type.Identifier.ValueText} {problem}"))
            .Concat(from file in types.Select(static item => item.File).Concat(files).Distinct()
                    from type in file.Syntax.DescendantNodes().OfType<DelegateDeclarationSyntax>()
                    select file.Report(type, $"{type.Identifier.ValueText} is a delegate"));
    }

    private static IEnumerable<string> Judge(BaseTypeDeclarationSyntax type)
    {
        if (type is EnumDeclarationSyntax)
            return [];
        if (type is not (InterfaceDeclarationSyntax or RecordDeclarationSyntax))
            return ["is a class or struct"];
        return ((TypeDeclarationSyntax)type).Members.Select(member => PlainMembers.FindProblem(member, type is InterfaceDeclarationSyntax)).OfType<string>();
    }
}
