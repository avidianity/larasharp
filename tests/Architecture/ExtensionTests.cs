using Larasharp.App.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Console;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class ExtensionTests
{
    private static readonly Type[] ApplicationTypes = Concrete(typeof(Application));
    private static readonly Type[] FrameworkTypes = Concrete(typeof(IServiceProviderModule));

    [Fact]
    public void FrameworkDoesNotReferenceTheApplication()
    {
        var references = typeof(IServiceProviderModule).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, assembly => assembly.Name == typeof(Application).Assembly.GetName().Name);
    }

    [Fact]
    public void ProvidersImplementTheLifecycle()
    {
        var providers = ApplicationTypes.Concat(FrameworkTypes)
            .Where(type => type.Name.EndsWith("ServiceProvider", StringComparison.Ordinal));
        Assert.NotEmpty(providers);
        Assert.All(providers, type => Assert.True(type.IsAssignableTo(typeof(IServiceProviderModule)), type.FullName));
    }

    [Fact]
    public void DriversImplementTheirSubsystemContract()
    {
        CheckDrivers("Cache", typeof(ICacheDriver));
        CheckDrivers("Filesystem", typeof(IFilesystemDriver));
        CheckDrivers("Queue", typeof(IQueueDriver));
    }

    [Fact]
    public void DiscoverableExtensionsHaveContractsAndConstructors()
    {
        foreach (var type in ApplicationTypes)
        {
            if (type.Name.EndsWith("Module", StringComparison.Ordinal))
                CheckExtension(type, typeof(IModule));
            Assert.False(type.Name.EndsWith("Endpoint", StringComparison.Ordinal), type.FullName);
            if (type.Name.EndsWith("Controller", StringComparison.Ordinal))
                Assert.True(type.IsAssignableTo(typeof(Larasharp.Framework.Http.Controllers.Controller)), type.FullName);
            if (type.Name.EndsWith("ServiceProvider", StringComparison.Ordinal))
                CheckExtension(type, typeof(IServiceProviderModule));
            if (type.Name.EndsWith("Command", StringComparison.Ordinal))
                CheckCommand(type);
        }
    }

    [Fact]
    public void ApplicationUsesPublicFrameworkApis()
    {
        var friends = typeof(IServiceProviderModule).Assembly.GetCustomAttributes(typeof(InternalsVisibleToAttribute), false);
        Assert.DoesNotContain(friends.Cast<InternalsVisibleToAttribute>(),
            friend => friend.AssemblyName == typeof(Application).Assembly.GetName().Name);
    }

    [Fact]
    public void DuplicateCommandNamesFailBeforeDispatch()
    {
        var registry = CommandRegistry.Create(AppContext.BaseDirectory);
        Assert.Throws<ArgumentException>(() => registry.Register("list {x}", "Duplicate", (_, _) => Task.CompletedTask));
    }

    private static void CheckCommand(Type type)
    {
        Assert.True(type.IsAssignableTo(typeof(ICommand)), type.FullName);
        if (!type.IsAssignableTo(typeof(Larasharp.App.Console.Commands.RuntimeCommand)))
        {
            Assert.True(type.IsDefined(typeof(CommandSignatureAttribute), inherit: false), type.FullName);
            Assert.Single(type.GetConstructors());
        }
    }

    private static void CheckExtension(Type type, Type contract)
    {
        Assert.True(type.IsAssignableTo(contract), type.FullName);
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
    }

    private static void CheckDrivers(string subsystem, Type contract)
    {
        var drivers = FrameworkTypes.Where(type => type.Namespace == $"Larasharp.Framework.{subsystem}.Drivers"
            && type.Name != nameof(ReservedJob));
        Assert.NotEmpty(drivers);
        Assert.All(drivers, type => Assert.True(type.IsAssignableTo(contract), type.FullName));
    }

    private static Type[] Concrete(Type marker) => marker.Assembly.GetTypes()
        .Where(type => type.IsClass && !type.IsAbstract && !type.IsNested && !type.ContainsGenericParameters
            && type.Namespace?.StartsWith("Larasharp.", StringComparison.Ordinal) == true).ToArray();
}
