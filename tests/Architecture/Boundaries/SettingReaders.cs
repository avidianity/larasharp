using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Bind calls to Env so aliases, constants and chained receivers count, but lookalike APIs do not.</summary>
internal sealed class SettingReaders
{
    private static readonly HashSet<string> Parsers = new(StringComparer.Ordinal)
    {
        "Parse", "TryParse", "Split", "TryCreate", "ToBoolean", "ToInt16", "ToInt32", "ToInt64", "ToDouble", "ToDecimal", "ToSingle",
    };

    private static readonly HashSet<string> ParserTypes = new(StringComparer.Ordinal)
    {
        "Boolean", "Byte", "SByte", "Int16", "Int32", "Int64", "UInt16", "UInt32", "UInt64", "Double", "Decimal", "Single",
        "String", "Enum", "Convert", "Uri",
    };

    private readonly List<(string Key, SourceFile File, SyntaxNode Call)> reads = [];
    internal List<Violation> Parsing { get; } = [];

    internal SettingReaders(IReadOnlyList<SourceFile> files)
    {
        var imports = SourceFile.ParseText("Imports.cs", "global using System; global using System.Collections.Generic; global using System.Linq;");
        var trees = files.Select(static file => file.Syntax.SyntaxTree).Append(imports.Syntax.SyntaxTree);
        var compilation = CSharpCompilation.Create("Settings", trees,
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location), MetadataReference.CreateFromFile(typeof(Uri).Assembly.Location)]);
        var env = compilation.GetTypeByMetadataName("Larasharp.Framework.Configuration.Env")
            ?? throw new InvalidOperationException("Cannot inspect Env.");
        var getters = env.GetMembers().OfType<IMethodSymbol>()
            .Where(static method => method.Parameters is [{ Name: "key" }, ..] && method.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
            .Select(static method => method.Name).ToHashSet(StringComparer.Ordinal);
        getters.UnionWith(["GetEnvironmentVariable", "ReadEnvironmentValue"]);
        foreach (var file in files)
            Inspect(file, compilation, env, getters);
    }

    private void Inspect(SourceFile file, CSharpCompilation compilation, INamedTypeSymbol env, HashSet<string> getters)
    {
        var calls = file.Syntax.DescendantNodes().OfType<InvocationExpressionSyntax>().ToArray();
        var candidates = calls.Where(call => getters.Contains(Name(call))).ToArray();
        var repository = file.Package == "Configuration" && file.TopLevelTypes.Any(static type => type.Identifier.ValueText == "ConfigRepository");
        if (candidates.Length == 0 && !repository && !file.Identifiers().Any(static token => token.ValueText == "Raw"))
            return;

        var model = compilation.GetSemanticModel(file.Syntax.SyntaxTree);
        var sources = new HashSet<SyntaxNode>();
        foreach (var call in candidates)
            InspectRead(file, call, model, env, sources);
        var raw = file.Syntax.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where(member => member.Name.Identifier.ValueText == "Raw"
                && model.GetSymbolInfo(member).Symbol is IPropertySymbol { ContainingType.Name: "SettingsStore" }).Cast<SyntaxNode>().ToHashSet();
        if (raw.Count > 0)
            InspectLookups(file, model, raw, sources);
        if (sources.Count != 0 || repository)
            FindParsing(file, calls, model, sources, repository);
    }

    private void InspectLookups(SourceFile file, SemanticModel model, HashSet<SyntaxNode> raw, HashSet<SyntaxNode> sources)
    {
        FollowLocals(file, model, raw);
        foreach (var receiver in raw)
        {
            var (key, lookup) = receiver.Parent switch
            {
                ElementAccessExpressionSyntax index when index.Expression == receiver => (index.ArgumentList.Arguments[0], (SyntaxNode)index),
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "TryGetValue" or "GetValueOrDefault",
                    Parent: InvocationExpressionSyntax call } => (call.ArgumentList.Arguments[0], (SyntaxNode)call),
                _ => default,
            };
            if (key is null)
                continue;
            if (model.GetConstantValue(key.Expression).Value is string name)
                reads.Add((name, file, receiver));
            sources.Add(lookup);
        }
    }

    private void InspectRead(SourceFile file, InvocationExpressionSyntax call, SemanticModel model, INamedTypeSymbol env, HashSet<SyntaxNode> sources)
    {
        if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method
            || SymbolEqualityComparer.Default.Equals(model.GetEnclosingSymbol(call.SpanStart)?.ContainingType, env))
            return;
        var index = KeyIndex(method, env);
        if (index < 0)
            return;
        var args = call.ArgumentList.Arguments;
        var key = args.FirstOrDefault(arg => arg.NameColon?.Name.Identifier.ValueText == method.Parameters[index].Name) ?? args[index];
        if (model.GetConstantValue(key.Expression).Value is string name)
            reads.Add((name, file, call));
        if (method.ReturnType.SpecialType == SpecialType.System_String || method.ReturnType.Name == "Secret")
            sources.Add(call);
    }

    private static int KeyIndex(IMethodSymbol method, INamedTypeSymbol env)
    {
        if (SymbolEqualityComparer.Default.Equals(method.ContainingType, env)
            || (method.Name == "GetEnvironmentVariable" && method.ContainingType.ToDisplayString() == "System.Environment"))
            return 0;
        return method is { Name: "ReadEnvironmentValue", ContainingType.Name: "SettingsStore", Parameters: [_, { Name: "key" }] } ? 1 : -1;
    }

    internal IEnumerable<Violation> Duplicates()
    {
        foreach (var group in reads.GroupBy(static read => read.Key, StringComparer.Ordinal))
        {
            if (group.Count() == 2 && IsSharedDatabaseKey(group.Key)
                && group.Select(static read => read.File.Package).Order(StringComparer.Ordinal).SequenceEqual(["Database.Postgres", "Database.Sqlite"]))
                continue;
            var first = group.First();
            foreach (var other in group.Skip(1))
                yield return other.File.Report(other.Call, $"{group.Key} also read at {first.File.Locate(first.Call.GetFirstToken())}");
        }
    }

    // Only the selected database driver reads these. SQLite rejects the two unsupported connection options.
    private static bool IsSharedDatabaseKey(string key) =>
        key is "DB_DATABASE" or "DB_STICKY" or "DB_TIMEOUT" or "DB_READ_HOSTS" or "DB_SSLMODE";

    private void FindParsing(SourceFile file, InvocationExpressionSyntax[] calls, SemanticModel model, HashSet<SyntaxNode> sources, bool repository)
    {
        FollowLocals(file, model, sources);
        foreach (var call in calls)
        {
            if (!IsParser(call, model))
                continue;
            var input = call.Expression switch
            {
                MemberAccessExpressionSyntax member when Name(call) == "Split" => member.Expression,
                MemberBindingExpressionSyntax when call.Parent is ConditionalAccessExpressionSyntax conditional => conditional.Expression,
                _ => call.ArgumentList.Arguments.FirstOrDefault()?.Expression,
            };
            if (repository || (input is not null && sources.Contains(input)))
                Parsing.Add(file.Report(call.GetFirstToken(), Name(call)));
        }
    }

    private static bool IsParser(InvocationExpressionSyntax call, SemanticModel model)
    {
        if (!Parsers.Contains(Name(call)) || model.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
            return false;
        var type = method.ContainingType;
        return type.ContainingNamespace.ToDisplayString() == "System"
            && ParserTypes.Contains(type.Name);
    }

    /// <summary>Follow only the value being bound. An argument or lookup key does not determine the returned value.</summary>
    private static void FollowLocals(SourceFile file, SemanticModel model, HashSet<SyntaxNode> sources)
    {
        var locals = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var node in file.Syntax.DescendantNodes())
        {
            if (node is IdentifierNameSyntax id && model.GetSymbolInfo(id).Symbol is ILocalSymbol local && locals.Contains(local))
                sources.Add(id);
            if (!sources.Contains(node))
                continue;
            var value = node;
            while (Carrier(value) is { } carrier)
                sources.Add(value = carrier);
            Bind(value, model, locals);
        }
    }

    /// <summary>The surrounding expression that still holds the same setting, such as <c>(text)</c> or <c>text.Trim()</c>.</summary>
    private static SyntaxNode? Carrier(SyntaxNode value) => value.Parent switch
    {
        ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax => value.Parent,
        BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression) => binary,
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member when member.Expression == value && IsTrim(call) => call,
        ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax call } conditional when conditional.Expression == value && IsTrim(call) => conditional,
        _ => null,
    };

    private static bool IsTrim(InvocationExpressionSyntax call) => Name(call) is "Trim" or "TrimStart" or "TrimEnd";

    private static void Bind(SyntaxNode value, SemanticModel model, HashSet<ISymbol> locals)
    {
        if (value is InvocationExpressionSyntax call && Name(call) == "TryGetValue")
        {
            if (model.AnalyzeDataFlow(call) is { Succeeded: true } flow)
                locals.UnionWith(flow.WrittenInside.OfType<ILocalSymbol>());
            return;
        }
        var target = value.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable),
            AssignmentExpressionSyntax assignment when assignment.Right == value => model.GetSymbolInfo(assignment.Left).Symbol,
            _ => null,
        };
        if (target is ILocalSymbol local)
            locals.Add(local);
        foreach (var binding in Bindings(value))
            if (model.GetDeclaredSymbol(binding) is ILocalSymbol symbol)
                locals.Add(symbol);
    }

    private static IEnumerable<SingleVariableDesignationSyntax> Bindings(SyntaxNode value)
    {
        IEnumerable<SyntaxNode> patterns = value.Parent switch
        {
            IsPatternExpressionSyntax test => [test.Pattern],
            SwitchStatementSyntax statement => statement.Sections.SelectMany(static section => section.Labels).OfType<CasePatternSwitchLabelSyntax>().Select(static label => label.Pattern),
            SwitchExpressionSyntax expression => expression.Arms.Select(static arm => arm.Pattern),
            _ => [],
        };
        return patterns.SelectMany(static pattern => pattern.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>());
    }

    private static string Name(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => "",
    };
}
