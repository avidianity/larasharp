using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class TypeNameTests
{
    private static readonly string[] OtherFolders = ["app", "installer", "tests"];

    [Fact]
    public void NoTypeIsAHelper() => KnownViolations.Check("helper-names",
        "a type name says what the type does, and 'Helper' says nothing.",
        "name the type after its work, or move its methods to their only caller.",
        from file in SourceFile.Framework.Concat(OtherFolders.SelectMany(SourceFile.Parse))
        from type in file.Syntax.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
        where Helper().IsMatch(type.Identifier.ValueText)
        select file.Report(type, type.Identifier.ValueText));

    [Fact]
    public void NoTwoPackagesHaveATypeWithTheSameName() => KnownViolations.Check("equal-names",
        "two packages do not have a top-level type with the same name, because a reader cannot tell which one is meant.",
        "rename the type that is less known, so that its name says what is different.",
        from item in SourceFile.Framework.SelectMany(static file => file.TopLevelTypes.Select(type => (file, type)))
        group item by (Name: item.type.Identifier.ValueText, Parameters: (item.type as TypeDeclarationSyntax)?.TypeParameterList?.Parameters.Count) into same
        let packages = same.Select(static item => item.file.Package).Distinct(StringComparer.Ordinal).ToArray()
        where packages.Length > 1
        select same.First().file.Report(same.First().type, $"{same.Key.Name} is also in {string.Join(", ", packages.Skip(1))}"));

    [Fact]
    public void NoPublicTypeIsLegacy() => KnownViolations.Check("legacy-names",
        "the name of a public type does not say 'Legacy', because that is the story of one application.",
        "name the type after what it is.",
        from file in SourceFile.Framework
        from type in file.Syntax.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
        where type.Modifiers.Any(SyntaxKind.PublicKeyword) && type.Identifier.ValueText.Contains("Legacy", StringComparison.Ordinal)
        select file.Report(type, type.Identifier.ValueText));

    /// <summary>The tests of a helper have its name too.</summary>
    [GeneratedRegex("Helpers?(Tests)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Helper();
}
