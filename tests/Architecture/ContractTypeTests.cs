using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class ContractTypeTests
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Fact]
    public void ContractsContainOnlyInterfacesAndTheirData()
    {
        var contracts = ExtensionTests.LoadFrameworkAssemblies().SelectMany(static assembly => assembly.GetTypes())
            .Where(static type => type.Namespace?.EndsWith(".Contracts", StringComparison.Ordinal) == true
                && !type.IsNested && !type.IsDefined(typeof(CompilerGeneratedAttribute))).ToHashSet();
        var data = contracts.Where(static type => !type.IsInterface).ToHashSet();
        var used = SignatureTypes(contracts, data);
        Assert.NotEmpty(data);
        Assert.All(data, type =>
        {
            Assert.Contains(type, used);
            if (type.IsEnum)
                return;
            Assert.True(type.GetMethod("<Clone>$", Declared) is not null, $"{type} is not a record.");
            Assert.All(type.GetMethods(Declared), method =>
                Assert.True(method.IsDefined(typeof(CompilerGeneratedAttribute)), $"{type}.{method.Name} has behavior."));
            Assert.DoesNotContain(type.GetFields(Declared), static field => field.IsStatic);
        });
    }

    [Fact]
    public void ImplementingAMarkerDoesNotPutARecordInASignature()
    {
        IDatabaseMarker marker = new Probe();
        var record = marker.GetType();
        Assert.DoesNotContain(record, SignatureTypes([typeof(IDatabaseMarker), record], [record]));
    }

    private interface IDatabaseMarker;

    private sealed record Probe : IDatabaseMarker;

    private static HashSet<Type> SignatureTypes(HashSet<Type> contracts, HashSet<Type> data)
    {
        var used = new HashSet<Type>();
        foreach (var method in contracts.Where(static type => type.IsInterface).SelectMany(static type => type.GetMethods()))
        {
            Visit(method.ReturnType);
            foreach (var parameter in method.GetParameters())
                Visit(parameter.ParameterType);
        }

        return used;

        void Visit(Type type)
        {
            if (!used.Add(type))
                return;
            if (type.GetElementType() is { } element)
                Visit(element);
            foreach (var argument in type.GetGenericArguments())
                Visit(argument);
            if (!data.Contains(type))
                return;
            foreach (var property in type.GetProperties())
                Visit(property.PropertyType);
            foreach (var derived in data.Where(candidate => candidate.BaseType == type))
                Visit(derived);
        }
    }
}
