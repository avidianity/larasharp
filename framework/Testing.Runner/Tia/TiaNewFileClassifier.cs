using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaNewFileClassifier
{
    private static readonly HashSet<string> TestAttributes = new(StringComparer.Ordinal)
    {
        "Fact", "FactAttribute", "Theory", "TheoryAttribute", "Test", "TestAttribute",
    };

    private static readonly HashSet<string> ControllerAttributes = new(StringComparer.Ordinal)
    {
        "ApiController", "ApiControllerAttribute", "Controller", "ControllerAttribute", "Route", "RouteAttribute",
    };

    private static readonly HashSet<string> FullInvalidationBaseTypes = new(StringComparer.Ordinal)
    {
        "Controller", "ControllerBase", "IMiddleware", "IHostedService", "BackgroundService",
        "IServiceProviderModule", "ServiceProvider",
    };

    private static readonly HashSet<string> RouteRegistrationMethods = new(StringComparer.Ordinal)
    {
        "MapGet", "MapPost", "MapPut", "MapDelete", "MapPatch", "MapMethods",
        "MapGroup", "MapControllers", "MapHub", "UseMiddleware", "AddHostedService",
    };

    internal static (bool FullInvalidation, string? Reason) ClassifyAddedFiles(
        string repoRoot,
        IReadOnlyList<string> addedFiles)
    {
        foreach (var relativePath in addedFiles)
        {
            if (!relativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                continue;

            var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
                continue;

            var kind = ClassifySource(File.ReadAllText(fullPath));
            if (kind is not null)
                return (true, $"new {kind} file added ({relativePath})");
        }

        return (false, null);
    }

    internal static string? ClassifySource(string sourceText)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
            return null;

        var root = CSharpSyntaxTree.ParseText(sourceText).GetCompilationUnitRoot();
        var hasTestMethods = HasAnyTestAttribute(root);

        foreach (var classDecl in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (ClassifyClass(classDecl, hasTestMethods) is { } classKind)
                return classKind;
        }

        if (!hasTestMethods && HasRouteRegistrationCall(root))
            return "route registration";

        return null;
    }

    private static string? ClassifyClass(ClassDeclarationSyntax classDecl, bool hasTestMethods)
    {
        if (HasAttributeIn(classDecl.AttributeLists, ControllerAttributes))
            return "controller";

        var baseKind = ClassifyBaseTypes(classDecl.BaseList);
        if (baseKind is not null)
            return baseKind;

        var name = classDecl.Identifier.ValueText;
        if (!hasTestMethods)
        {
            if (name.EndsWith("Controller", StringComparison.Ordinal))
                return "controller";
            if (name.EndsWith("Middleware", StringComparison.Ordinal) || HasMiddlewareInvokeMethod(classDecl))
                return "middleware";
            if (name.EndsWith("ServiceProvider", StringComparison.Ordinal))
                return "DI service provider";
        }

        return null;
    }

    private static string? ClassifyBaseTypes(BaseListSyntax? baseList)
    {
        if (baseList is null)
            return null;

        foreach (var baseType in baseList.Types)
        {
            var simpleName = ExtractTypeIdentifier(baseType.Type);
            if (!FullInvalidationBaseTypes.Contains(simpleName))
                continue;

            return simpleName switch
            {
                "Controller" or "ControllerBase" => "controller",
                "IMiddleware" => "middleware",
                "IHostedService" or "BackgroundService" => "hosted service",
                _ => "DI service provider",
            };
        }

        return null;
    }

    private static bool HasMiddlewareInvokeMethod(ClassDeclarationSyntax classDecl)
    {
        foreach (var method in classDecl.Members.OfType<MethodDeclarationSyntax>())
        {
            var name = method.Identifier.ValueText;
            if (!name.Equals("Invoke", StringComparison.Ordinal) && !name.Equals("InvokeAsync", StringComparison.Ordinal))
                continue;

            if (method.ParameterList.Parameters.Any(static p =>
                p.Type is not null && ExtractTypeIdentifier(p.Type).Equals("HttpContext", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasRouteRegistrationCall(CompilationUnitSyntax root)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var methodName = invocation.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                _ => null,
            };
            if (methodName is not null && RouteRegistrationMethods.Contains(methodName))
                return true;
        }

        return false;
    }

    private static bool HasAnyTestAttribute(CompilationUnitSyntax root) =>
        root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Any(static method => HasAttributeIn(method.AttributeLists, TestAttributes));

    private static bool HasAttributeIn(SyntaxList<AttributeListSyntax> lists, HashSet<string> targetNames)
    {
        foreach (var list in lists)
        {
            foreach (var attr in list.Attributes)
            {
                var name = ExtractTypeIdentifier(attr.Name);
                if (targetNames.Contains(name))
                    return true;
            }
        }

        return false;
    }

    private static string ExtractTypeIdentifier(TypeSyntax type) =>
        type switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            QualifiedNameSyntax qualified => ExtractTypeIdentifier(qualified.Right),
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => type.ToString(),
        };
}
