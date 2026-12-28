using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Unit.Configuration;
using Larasharp.Tests.Unit.Database.Drivers;
using Larasharp.Tests.Unit.Events;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

/// <summary>The packages register after the framework and before the application, which can replace a package provider.</summary>
public sealed class PackageProvidersTests
{
    [Fact]
    public void ExplicitTenancyTakesThePlaceOfTheGeneratedOneBeforeCells()
    {
        var definition = Define(
            static () => [new TenancyServiceProvider(), new CellsTenancyServiceProvider()],
            static () => [new First(), new TenancyServiceProvider()]);
        var services = new ServiceCollection();
        services.AddLogging();
        var settings = EventDeferralTests.LocalOptions("APP_INSTANCE=cell-a\nDB_CONNECTION=pgsql\nDB_DATABASE=app");
        settings.Change<TenancyOptions>(static (tenancy, _) => tenancy with { Header = "X-Customer" });
        FrameworkProviders.Register(services, settings, definition, []);

        using var provider = services.BuildServiceProvider();
        Assert.Equal("X-Customer", provider.GetRequiredService<TenancyOptions>().Header);
        Assert.IsType<CellGate>(provider.GetRequiredService<ITenantGate>());
        Assert.Equal(
            [typeof(TenancyServiceProvider), typeof(CellsTenancyServiceProvider), typeof(First)],
            definition.CreateProviders().Select(static module => module.GetType()));
    }

    /// <summary>The generated package list registers each database driver once.</summary>
    [Theory]
    [InlineData("pgsql", typeof(PostgresDatabaseServiceProvider), 1)]
    [InlineData("sqlite", typeof(SqliteDatabaseServiceProvider), 0)]
    public void ADatabasePackageRegistersItselfOnce(string driver, Type package, int dataSources)
    {
        var definition = Application.Configure();
        Assert.Contains(definition.CreateProviders(), provider => provider.GetType() == package);
        var services = new ServiceCollection();
        FrameworkProviders.Register(services, CodeSettingsTests.Load($"DB_CONNECTION={driver}\nDB_DATABASE=app\nDB_PASSWORD=secret"), definition, []);
        Assert.Single(services, service => service.ServiceType == typeof(IDatabaseDriver) && Equals(service.ServiceKey, driver));
        Assert.Equal(dataSources, services.Count(static service => service.ServiceType == typeof(NpgsqlDataSource)));
    }

    [Fact]
    public void PackagesSeeTheSettingsAndRegisterBeforeTheApplication()
    {
        var definition = Define(static () => [new Second()], static () => [new First()]);
        var services = new ServiceCollection();
        FrameworkProviders.Register(services, EventDeferralTests.LocalOptions("MAIL_MAILER=array"), definition, []);
        Assert.Equal(["second:array", "first"], services.Where(static service => service.ServiceType == typeof(string)).Select(static service => service.ImplementationInstance));
    }

    [Fact]
    public void EachHostGetsNewProvidersAndEveryCommandOnce()
    {
        var definition = Define(static () => [new Second(), new Third()], static () => [new Second()]);
        Assert.NotSame(definition.CreateProviders()[0], definition.CreateProviders()[0]);
        Assert.Equal([typeof(Second), typeof(Third)], definition.CreateProviders().Select(static provider => provider.GetType()));
        Assert.Equal([typeof(JourneyEchoCommand)], definition.CreateCommands().CommandEntries);
    }

    [Theory]
    [InlineData(typeof(First))]
    [InlineData(typeof(ConsoleCommand))]
    public void AProviderCannotOfferATypeThatIsNoCommand(Type type) =>
        Assert.Contains("is no command", Assert.Throws<ArgumentException>(() => CommandEntry.FromType(type)).Message, StringComparison.Ordinal);

    [Fact]
    public void ApplicationWithoutPackagesHasOnlyItsOwnProviders()
    {
        Assert.Empty(ApplicationDefinition.Create(typeof(Application).Assembly).CreateProviders());
        Assert.Throws<ArgumentNullException>(() => ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(null!));
    }

    [Fact]
    public async Task ConfigShowListsTheSectionOfAPackageWithoutItsSecrets()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nSAMPLE_HOST=redis\nSAMPLE_LOGIN=private\n", TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var exit = await Define(static () => [new Sample()], static () => []).CreateConsole(fixture.Root)
            .RunAsync(["config:show", "sample"], output, output, input: null, TestContext.Current.CancellationToken);
        Assert.Equal(
            (0, $"File: .env{Environment.NewLine}SAMPLE_HOST=redis{Environment.NewLine}SAMPLE_LOGIN=***{Environment.NewLine}"),
            (exit, output.ToString()));
    }

    [Fact]
    public async Task ContractHostAcceptsAPackageWithSettings()
    {
        using var fixture = new Fixture();
        var snapshot = "--snapshot=" + Path.Combine(fixture.Root, "openapi.json");
        var console = Define(static () => [new Sample()], static () => []).CreateConsole(fixture.Root);
        string[][] commands = [["route:list"], ["contract:generate", Path.Combine(fixture.Root, "openapi.json")], ["contract:check", snapshot]];
        foreach (var command in commands)
        {
            using var output = new StringWriter();
            Assert.True(await console.RunAsync(command, output, output, input: null, TestContext.Current.CancellationToken) == 0, output.ToString());
        }
    }

    private static ApplicationDefinition Define(
        Func<IEnumerable<IServiceProviderModule>> packages, Func<IEnumerable<IServiceProviderModule>> application) =>
        ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(packages).WithProviders(application);

    private sealed class First : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => services.AddSingleton("first");
    }

    private sealed class Second : IServiceProviderModule, ICommandProvider
    {
        public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(JourneyEchoCommand)];

        public void Register(IServiceCollection services) => services.AddSingleton("second:" + services.Settings<MailSettings>().Mailer);
    }

    private sealed class Third : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => services.AddSingleton("third");
    }

    private sealed class Sample : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => services.AddSettings<SampleSettings>();
    }
}
