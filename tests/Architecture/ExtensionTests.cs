using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Console;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class ExtensionTests
{
    private static readonly Assembly[] FrameworkAssemblies = LoadFrameworkAssemblies();
    private static readonly Type[] ApplicationTypes = Concrete(typeof(Application).Assembly);
    private static readonly Type[] FrameworkTypes = FrameworkAssemblies.SelectMany(Concrete).ToArray();

    [Fact]
    public void FrameworkDoesNotReferenceTheApplication()
    {
        var appName = typeof(Application).Assembly.GetName().Name;
        foreach (var assembly in FrameworkAssemblies)
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == appName);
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
        CheckDrivers("Authentication", typeof(IAuthGuard));
        CheckDrivers("Broadcasting", typeof(IBroadcastDriver));
        CheckDrivers("Cache", typeof(ICacheDriver));
        CheckDrivers("Database", typeof(IDatabaseDriver));
        CheckDrivers("Filesystem", typeof(IFilesystemDriver));
        CheckDrivers("Hashing", typeof(IHasher));
        CheckDrivers("OAuth", typeof(IAuthGuard));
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
        var appName = typeof(Application).Assembly.GetName().Name;
        foreach (var assembly in FrameworkAssemblies)
        {
            var friends = assembly.GetCustomAttributes(typeof(InternalsVisibleToAttribute), false);
            Assert.DoesNotContain(friends.Cast<InternalsVisibleToAttribute>(), friend => friend.AssemblyName == appName);
        }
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
        if (!type.IsAssignableTo(typeof(Larasharp.Framework.Bootstrap.Console.Commands.RuntimeCommand)))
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
        var drivers = FrameworkTypes.Where(type => type.Namespace == $"Larasharp.Framework.{subsystem}.Drivers");
        Assert.NotEmpty(drivers);
        Assert.All(drivers, type => Assert.True(type.IsAssignableTo(contract), type.FullName));
    }

    internal static Assembly[] LoadFrameworkAssemblies()
    {
        var root = typeof(Larasharp.Framework.Bootstrap.ApplicationServices).Assembly;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var loaded = new List<Assembly>();
        var queue = new Queue<Assembly>([
            root,
            typeof(Larasharp.Framework.Testing.CacheFake).Assembly,
            typeof(Larasharp.Framework.OAuth.OAuthServiceProvider).Assembly,
            typeof(Larasharp.Framework.Mcp.McpServiceProvider).Assembly,
            typeof(Larasharp.Framework.Database.SqlTranslation).Assembly,
            typeof(Larasharp.Framework.Tenancy.TenancyServiceProvider).Assembly,
            typeof(Larasharp.Framework.Tenancy.CellsTenancyServiceProvider).Assembly,
            typeof(Larasharp.Framework.Tenancy.CellControl).Assembly,
            Assembly.Load("Larasharp.Tenancy.Cells.Router"),
        ]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var name = current.GetName().Name;
            if (name is null || !name.StartsWith("Larasharp.", StringComparison.Ordinal) || name is "Larasharp.App" or "Larasharp.Tests" or "Larasharp.Installer" || !visited.Add(name))
                continue;
            loaded.Add(current);
            foreach (var reference in current.GetReferencedAssemblies())
            {
                if (reference.Name?.StartsWith("Larasharp.", StringComparison.Ordinal) == true)
                    queue.Enqueue(Assembly.Load(reference));
            }
        }

        return [.. loaded];
    }

    private static Type[] Concrete(Assembly assembly) => assembly.GetTypes()
        .Where(type => type.IsClass && !type.IsAbstract && !type.IsNested && !type.ContainsGenericParameters
            && type.Namespace?.StartsWith("Larasharp.", StringComparison.Ordinal) == true).ToArray();
}
