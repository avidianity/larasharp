using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class ModuleLayoutTests
{
    private const string Framework = "Larasharp.Framework.";
    private const string Modules = "Larasharp.App.Modules.";

    [Fact]
    public void ContractsAndProvidersHaveDedicatedLocations()
    {
        var types = ExtensionTests.LoadFrameworkAssemblies().SelectMany(assembly => assembly.GetTypes()).Where(type => !type.IsNested
            && type.Namespace?.StartsWith(Framework, StringComparison.Ordinal) == true);
        foreach (var type in types)
        {
            var subsystem = type.Namespace![Framework.Length..].Split('.')[0];
            var root = Framework + subsystem;
            if (type.IsInterface)
                Assert.Equal(root + ".Contracts", type.Namespace);
            if (type.Name.EndsWith("ServiceProvider", StringComparison.Ordinal))
            {
                Assert.Equal(subsystem == "Http" ? root + ".Bootstrap" : root, type.Namespace);
                var name = subsystem switch { "Events" => "Event", "Notifications" => "Notification", _ => subsystem };
                var assembly = type.Assembly.GetName().Name!;
                var prefix = $"Larasharp.{subsystem}.";
                var expected = assembly.StartsWith(prefix, StringComparison.Ordinal)
                    ? assembly[prefix.Length..].Replace(".", "", StringComparison.Ordinal) + name + "ServiceProvider"
                    : name + "ServiceProvider";
                Assert.Equal(expected, type.Name);
            }
        }
    }

    [Fact]
    public void BackendsLiveInTheirSubsystem()
    {
        CheckImplementations<ILogDriver>("Logging.Drivers");
        CheckImplementations<IMailTransport>("Mail.Transports");
        CheckImplementations<INotificationTransport>("Notifications.Transports");
        CheckImplementations<INotificationChannel>("Notifications.Channels");
    }

    [Fact]
    public void EachApplicationModuleOwnsOneProvider()
    {
        var modules = typeof(Application).Assembly.GetTypes()
            .Where(type => !type.IsNested && type.Namespace?.StartsWith(Modules, StringComparison.Ordinal) == true)
            .GroupBy(type => type.Namespace![Modules.Length..].Split('.')[0], StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var provider = Assert.Single(module, type => type.IsAssignableTo(typeof(IModule)));
            Assert.Equal(Modules + module.Key, provider.Namespace);
            Assert.Equal(module.Key + "Module", provider.Name);
            foreach (var type in module)
                CheckApplicationType(type, Modules + module.Key);
        }
    }

    private static void CheckApplicationType(Type type, string root)
    {
        var folder = type.Name switch
        {
            var name when name.EndsWith("Controller", StringComparison.Ordinal) => "Http.Controllers",
            var name when name.EndsWith("Request", StringComparison.Ordinal) => "Http.Requests",
            var name when name.EndsWith("InputValidator", StringComparison.Ordinal) => "Mcp",
            var name when name.EndsWith("Validator", StringComparison.Ordinal) => "Http.Validators",
            var name when name.EndsWith("Action", StringComparison.Ordinal) => "Actions",
            var name when name.EndsWith("Job", StringComparison.Ordinal) => "Jobs",
            _ => null,
        };
        if (folder is not null)
            Assert.Equal(root + "." + folder, type.Namespace);
    }

    private static void CheckImplementations<T>(string folder)
    {
        var types = ExtensionTests.LoadFrameworkAssemblies().SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(T))
                && type.Namespace != Framework + "Testing");
        Assert.NotEmpty(types);
        Assert.All(types, type => Assert.Equal(Framework + folder, type.Namespace));
    }

    [Fact]
    public void SqlFilesLiveInKnownDriverFolders()
    {
        HashSet<string> knownDrivers = new(["pgsql", "sqlite"], StringComparer.Ordinal);
        var root = ProjectRoot.Find(AppContext.BaseDirectory);
        var found = 0;

        foreach (var area in new[] { "framework", "database", "app" })
        {
            var areaPath = Path.Combine(root, area);
            Assert.True(Directory.Exists(areaPath), $"Expected directory '{area}' to exist.");
            var files = Directory.EnumerateFiles(areaPath, "*", SearchOption.AllDirectories)
                .Where(path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                    && !IsBuildOutput(Path.GetRelativePath(root, path)))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            if (area is "framework" or "database")
                Assert.NotEmpty(files);
            found += files.Length;
            foreach (var file in files)
            {
                var parent = Path.GetFileName(Path.GetDirectoryName(file));
                Assert.True(
                    parent is not null && knownDrivers.Contains(parent),
                    $"SQL file '{Path.GetRelativePath(root, file)}' must sit in a known driver folder ({string.Join(", ", knownDrivers)}).");
            }
        }

        Assert.True(found > 0);
    }

    private static bool IsBuildOutput(string relativePath) =>
        relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment is "bin" or "obj");
}
