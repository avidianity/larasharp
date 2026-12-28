using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Reflection;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>A third party brings the SQL of a package for its own driver.</summary>
public sealed class AcmePackageSqlTests
{
    /// <summary>Is compiled as an assembly of its own, so that it sees only public types.</summary>
    private const string Source = """
        using Larasharp.Framework.Database;
        using Larasharp.Framework.Foundation.Contracts;
        using Microsoft.Extensions.DependencyInjection;
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;

        public sealed class ShopProvider : IServiceProviderModule
        {
            public void Register(IServiceCollection services)
            {
                services.AddSingleton(new PackageSql("Sample.Shop", "acme", typeof(ShopProvider).Assembly, "Acme.Shop.Sql") { MigrationFolder = "database/shop" });
                foreach (var files in PackageSql.FindAll("Sample.Orders", typeof(ShopProvider).Assembly, "Acme.Orders.Sql"))
                    services.AddSingleton(files);
            }

            public static async Task<List<string>> SellAsync(IServiceProvider services, CancellationToken token)
            {
                var files = services.GetRequiredService<PackageSqlFiles>();
                files.Check();
                await files.Central("Sample.Shop").ExecuteAsync("add", token, ("name", "first"), ("not_used", 1));
                await files.Separate("Sample.Orders", "orders").ExecuteAsync("ping", token);
                return await files.Central("Sample.Shop").ListAsync("list", row => row.GetString(0), token);
            }
        }
        """;

    private static readonly (string Name, string Sql)[] Resources =
    [
        ("Acme.Shop.Sql.acme.add", "insert into acme_items (name) values (@name)"),
        ("Acme.Shop.Sql.acme.list", "select name from acme_items"),
        ("Acme.Shop.Sql.acme.migrations.1_create_shop", "create table acme_items (name text not null);"),
        ("Acme.Orders.Sql.acme.ping", "select 1"),
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADriverOfAThirdPartyPublishesAndLoadsItsFilesWithPublicTypesOnly()
    {
        using var workspace = new TempWorkspace();
        SqliteTestFixture.WriteSqliteEnv(workspace, "AcmeApp", "acme", "not-used");
        await File.AppendAllTextAsync(workspace.PathOf(".env"), $"ACME_FILE={workspace.PathOf("acme.db")}\n", Token).ConfigureAwait(true);
        var shop = (IServiceProviderModule)Activator.CreateInstance(Compile().GetType("ShopProvider", throwOnError: true)!)!;

        var published = await RunAsync(workspace, shop, "migrations:publish").ConfigureAwait(true);
        var file = Path.GetFileName(Assert.Single(Directory.GetFiles(workspace.PathOf("database", "shop", "acme"))));
        Assert.EndsWith("_create_shop.sql", file, StringComparison.Ordinal);
        Assert.Equal((0, $"Created database/shop/acme/{file}\nNext, run 'migrate'.\n", ""), published);
        Assert.Equal(
            (0, $"The migration already exists: {file}\nThere is nothing to publish.\n", ""),
            await RunAsync(workspace, shop, "migrations:publish").ConfigureAwait(true));

        File.Move(workspace.PathOf("database", "shop", "acme", file), Path.Combine(workspace.CreateSubdirectory("database/migrations/acme"), file));
        var (exit, _, error) = await RunAsync(workspace, shop, "migrate").ConfigureAwait(true);
        Assert.True(exit == 0, error);

        var services = Build(workspace, new AcmeDatabaseServiceProvider(), shop);
        await using var lifetime = services.ConfigureAwait(true);
        var sold = (Task<List<string>>)shop.GetType().GetMethod("SellAsync")!.Invoke(null, [services, Token])!;
        Assert.Equal(["first"], await sold.ConfigureAwait(true));
    }

    /// <summary>The first request would otherwise find the missing files.</summary>
    [Theory]
    [InlineData(true, "Sample.Shop has no SQL for the database driver 'sqlite'.")]
    [InlineData(false, null)]
    public async Task TheApplicationStartsWithoutTheFilesOnlyWhenNobodyNeedsThem(bool isRequired, string? expected)
    {
        using var workspace = new TempWorkspace();
        SqliteTestFixture.WriteSqliteEnv(workspace, "AcmeApp", "sqlite", workspace.PathOf("app.sqlite"));
        var files = new PackageSql("Sample.Shop", "pgsql", new SqlAssembly(("pgsql.find", "select 1")), SqlAssembly.Prefix) { IsRequired = isRequired };
        var definition = Define(new SqliteDatabaseServiceProvider(), new Files(files));

        var error = await Record.ExceptionAsync(() => ConsoleHost.RunAsync(definition, workspace.Root, static (_, _) => Task.CompletedTask, Token)).ConfigureAwait(true);

        Assert.Equal(expected, error?.Message);
        Assert.Equal(isRequired, error is InvalidDataException);
    }

    private static Assembly Compile()
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(static path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "Acme.Shop", [CSharpSyntaxTree.ParseText(Source)], references, new(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, manifestResources: Resources.Select(static file =>
            new ResourceDescription(file.Name + ".sql", () => new MemoryStream(Encoding.UTF8.GetBytes(file.Sql)), isPublic: true)));
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        return Assembly.Load(image.ToArray());
    }

    private static ServiceProvider Build(TempWorkspace workspace, params IServiceProviderModule[] packages)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ConfigurationServiceProvider(SettingsStore.Load(workspace.PathOf(".env"))).Register(services);
        new DatabaseServiceProvider().Register(services);
        foreach (var package in packages)
            package.Register(services);
        return services.BuildServiceProvider();
    }

    private static ApplicationDefinition Define(params IServiceProviderModule[] packages) =>
        ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(() => packages);

    private static async Task<(int Exit, string Output, string Error)> RunAsync(TempWorkspace workspace, IServiceProviderModule shop, params string[] arguments)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var exit = await Define(new AcmeDatabaseServiceProvider(), shop).CreateConsole(workspace.Root).RunAsync(arguments, output, error, input: null, Token).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class Files(PackageSql files) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => services.AddSingleton(files);
    }
}
