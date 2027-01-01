using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaStaticAnalyzer
{
    internal static TiaStaticSymbols AnalyzeSource(string sourceText)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
            return TiaStaticSymbols.Empty;

        var root = CSharpSyntaxTree.ParseText(sourceText).GetCompilationUnitRoot();
        var declared = new SortedSet<string>(StringComparer.Ordinal);
        var referenced = new SortedSet<string>(StringComparer.Ordinal);

        CollectDeclarations(root, declared, referenced);
        CollectReferences(root, referenced);

        return new TiaStaticSymbols([.. declared], [.. referenced]);
    }

    private static void CollectDeclarations(
        CompilationUnitSyntax root,
        SortedSet<string> declared,
        SortedSet<string> referenced)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case FieldDeclarationSyntax field when field.Modifiers.Any(SyntaxKind.ConstKeyword):
                    AddConstField(field, declared);
                    break;
                case EnumDeclarationSyntax enumDecl:
                    AddEnum(enumDecl, declared);
                    break;
                case StructDeclarationSyntax structDecl:
                    AddLayoutType(structDecl.Identifier.ValueText, structDecl.Modifiers, declared, referenced);
                    break;
                case RecordDeclarationSyntax recordDecl:
                    AddLayoutType(recordDecl.Identifier.ValueText, recordDecl.Modifiers, declared, referenced);
                    break;
                case ClassDeclarationSyntax classDecl:
                    AddClassSymbols(classDecl, declared, referenced);
                    break;
                case InterfaceDeclarationSyntax ifaceDecl when ifaceDecl.Modifiers.Any(SyntaxKind.PartialKeyword):
                    AddPartialName(ifaceDecl.Identifier.ValueText, declared, referenced);
                    break;
            }
        }
    }

    private static void AddConstField(FieldDeclarationSyntax field, SortedSet<string> declared)
    {
        foreach (var variable in field.Declaration.Variables)
            declared.Add(variable.Identifier.ValueText);

        if (field.Parent is BaseTypeDeclarationSyntax parentType)
            declared.Add(parentType.Identifier.ValueText);
    }

    private static void AddEnum(EnumDeclarationSyntax enumDecl, SortedSet<string> declared)
    {
        declared.Add(enumDecl.Identifier.ValueText);
        foreach (var member in enumDecl.Members)
            declared.Add(member.Identifier.ValueText);
    }

    private static void AddLayoutType(
        string name,
        SyntaxTokenList modifiers,
        SortedSet<string> declared,
        SortedSet<string> referenced)
    {
        declared.Add(name);
        if (modifiers.Any(SyntaxKind.PartialKeyword))
            referenced.Add(name);
    }

    private static void AddClassSymbols(
        ClassDeclarationSyntax classDecl,
        SortedSet<string> declared,
        SortedSet<string> referenced)
    {
        var name = classDecl.Identifier.ValueText;
        if (classDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            AddPartialName(name, declared, referenced);

        if (IsAttributeClass(classDecl, name))
        {
            declared.Add(name);
            if (name.EndsWith("Attribute", StringComparison.Ordinal) && name.Length > "Attribute".Length)
                declared.Add(name[..^"Attribute".Length]);
        }
    }

    private static void AddPartialName(string name, SortedSet<string> declared, SortedSet<string> referenced)
    {
        declared.Add(name);
        referenced.Add(name);
    }

    private static bool IsAttributeClass(ClassDeclarationSyntax classDecl, string name)
    {
        if (name.EndsWith("Attribute", StringComparison.Ordinal))
            return true;

        if (classDecl.BaseList is null)
            return false;

        foreach (var baseType in classDecl.BaseList.Types)
        {
            var text = baseType.Type.ToString();
            if (text.EndsWith("Attribute", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static void CollectReferences(CompilationUnitSyntax root, SortedSet<string> referenced)
    {
        foreach (var node in root.DescendantNodes())
        {
            if (node is IdentifierNameSyntax identifier)
            {
                var name = identifier.Identifier.ValueText;
                if (name.Length > 1)
                    referenced.Add(name);
            }
            else if (node is AttributeSyntax attribute)
            {
                var attrName = ExtractSimpleName(attribute.Name);
                if (attrName.Length > 1)
                {
                    referenced.Add(attrName);
                    if (!attrName.EndsWith("Attribute", StringComparison.Ordinal))
                        referenced.Add(attrName + "Attribute");
                }
            }
        }
    }

    private static string ExtractSimpleName(NameSyntax name) =>
        name switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => name.ToString(),
        };
}
