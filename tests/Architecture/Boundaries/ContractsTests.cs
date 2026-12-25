using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class ContractsTests
{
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
        var used = FindUsed([.. types.Select(static item => item.Type)]);
        return (from item in types
                from problem in Judge(item.Type, used)
                select item.File.Report(item.Type, $"{item.Type.Identifier.ValueText} {problem}"))
            .Concat(from file in types.Select(static item => item.File).Concat(files).Distinct()
                    from type in file.Syntax.DescendantNodes().OfType<DelegateDeclarationSyntax>()
                    select file.Report(type, $"{type.Identifier.ValueText} is a delegate"));
    }

    private static IEnumerable<string> Judge(BaseTypeDeclarationSyntax type, HashSet<string> used)
    {
        if (type is EnumDeclarationSyntax)
            return used.Contains(type.Identifier.ValueText) ? [] : ["is in no signature of a contract"];
        if (type is not (InterfaceDeclarationSyntax or RecordDeclarationSyntax))
            return ["is a class or struct"];
        var behaviour = ((TypeDeclarationSyntax)type).Members.Select(member => PlainMembers.FindProblem(member, type is InterfaceDeclarationSyntax)).OfType<string>();
        return used.Contains(type.Identifier.ValueText) ? behaviour : behaviour.Append("is in no signature of a contract");
    }

    /// <summary>Starts with the interfaces, and adds the types that they name, the types that those name, and the cases of a base record.</summary>
    private static HashSet<string> FindUsed(BaseTypeDeclarationSyntax[] types)
    {
        var used = types.OfType<InterfaceDeclarationSyntax>().Select(static type => type.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        int before;
        do
        {
            before = used.Count;
            foreach (var type in types)
            {
                if (used.Contains(type.Identifier.ValueText))
                    used.UnionWith(Names(type));
                else if (type.BaseList is { } bases && Names(bases).Any(used.Contains))
                    used.Add(type.Identifier.ValueText);
            }
        }
        while (used.Count > before);
        return used;
    }

    /// <summary>Returns the names in the signatures of a type, and not the names in the bodies of its members.</summary>
    private static IEnumerable<string> Names(SyntaxNode node) => node
        .DescendantNodes(static child => child is not (BlockSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax))
        .OfType<SimpleNameSyntax>().Select(static name => name.Identifier.ValueText);
}
