using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Larasharp.Framework.Foundation.Generators;

/// <summary>Finds application types whose constructors are reached through reflection.</summary>
internal static class DiscoveredTypes
{
    internal static string Dependencies(Compilation compilation, CancellationToken token)
    {
        var candidates = Classes(compilation.Assembly.GlobalNamespace).ToArray();
        var dependencies = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var events = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var type in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (IsDiscovered(type))
                dependencies.Add(type);
            foreach (var contract in type.AllInterfaces.Where(static item =>
                ContractName(item) == "Larasharp.Framework.Events.Contracts.IListener`1"))
            {
                dependencies.Add(type);
                if (contract.TypeArguments[0] is INamedTypeSymbol handled)
                    events.Add(handled);
            }
        }

        if (events.Count > 0)
            dependencies.UnionWith(candidates.Where(type => Hierarchy(type).Any(events.Contains) || type.AllInterfaces.Any(events.Contains)));

        return string.Join("\n", dependencies.Select(Argument).OrderBy(static name => name, StringComparer.Ordinal));
    }

    private static IEnumerable<INamedTypeSymbol> Classes(INamespaceOrTypeSymbol parent)
    {
        foreach (var member in parent.GetMembers())
        {
            if (member is INamespaceSymbol space)
            {
                foreach (var nested in Classes(space))
                    yield return nested;
            }
            else if (member is INamedTypeSymbol { IsGenericType: false, IsFileLocal: false } type)
            {
                if (!type.IsAbstract && type.TypeKind is TypeKind.Class or TypeKind.Struct)
                    yield return type;
                foreach (var nested in Classes(type))
                    yield return nested;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> Hierarchy(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            yield return current;
    }

    private static readonly HashSet<string> Contracts = new(StringComparer.Ordinal)
    {
        "Larasharp.Framework.Foundation.Contracts.IServiceProviderModule",
        "Larasharp.Framework.Console.Contracts.ICommand",
        "Larasharp.Framework.Database.Contracts.ISeeder",
        "Larasharp.Framework.Tenancy.Contracts.ITenantSeeder",
        "Larasharp.Framework.Authorization.Contracts.IResourcePolicy`1",
        "Larasharp.Framework.Authorization.Contracts.IPolicy`1",
        "Larasharp.Framework.Authorization.Contracts.IAsyncPolicy`1",
        "Larasharp.Framework.Broadcasting.Contracts.IShouldBroadcast",
        "Larasharp.Framework.Broadcasting.Contracts.IBroadcastChannel",
        "FluentValidation.IValidator",
    };

    private static string ContractName(INamedTypeSymbol type) =>
        type.ContainingNamespace.ToDisplayString() + "." + type.MetadataName;

    private static bool IsDiscovered(INamedTypeSymbol type) =>
        Hierarchy(type).Any(static item => item.ToDisplayString() is
            "Larasharp.Framework.Queue.Job" or
            "Larasharp.Framework.Notifications.Notification" or
            "Larasharp.Framework.Http.Controllers.Controller")
        || type.AllInterfaces.Any(static contract => Contracts.Contains(ContractName(contract)));

    /// <summary>Names the type as text, because generated code cannot refer to private or obsolete types.</summary>
    private static string Argument(INamedTypeSymbol type)
    {
        var name = ReflectionName(type);
        return SymbolDisplay.FormatLiteral(name, true) + ", " + SymbolDisplay.FormatLiteral(type.ContainingAssembly.Name, true);
    }

    private static string ReflectionName(INamedTypeSymbol type)
    {
        if (type.ContainingType is { } containing)
            return ReflectionName(containing) + "+" + type.MetadataName;

        var parts = new Stack<string>();
        parts.Push(type.MetadataName);
        for (var ns = type.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            parts.Push(ns.MetadataName);
        return string.Join(".", parts);
    }
}
