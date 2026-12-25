using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Reflection;

namespace Larasharp.Framework.Tenancy;

/// <summary>Lists the commands of all parts. The settings are read only when a command runs, so the list works without them.</summary>
internal sealed class ControlCommands(string root, IReadOnlyList<IServiceProviderModule> parts)
{
    internal CommandRegistry CreateRegistry()
    {
        var registry = CommandRegistry.Create(root, source: false);
        foreach (var type in parts.OfType<ICommandProvider>().SelectMany(static part => part.Commands))
        {
            var signature = type.GetCustomAttribute<CommandSignatureAttribute>()
                ?? throw new InvalidOperationException($"Command {type.Name} has no {nameof(CommandSignatureAttribute)}.");
            registry.Register(
                signature.Signature,
                signature.Description,
                context => RunAsync(type, context),
                new CommandOptions(signature.Aliases, signature.Hidden));
        }

        return registry;
    }

    internal ServiceProvider CreateServices(ControlSettings settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton(settings.Servers);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDatabaseManager>(static provider => new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { [ControlSql.Driver] = new PostgresDatabaseDriver() },
            Named(provider.GetRequiredService<ControlSettings>().Central)));
        services.AddSingleton<ControlDatabase>();
        foreach (var part in parts)
            part.Register(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>Lets the tool tell its own connections apart from those of an application with the same login.</summary>
    private static DatabaseConnectionOptions Named(DatabaseConnectionOptions central) => central with
    {
        ConnectionString = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(central, readOnly: false))
        {
            ApplicationName = "larasharp-control-reader",
        }.ConnectionString,
    };

    private async Task<int> RunAsync(Type type, ConsoleContext context)
    {
        ControlSettings settings;
        try
        {
            settings = ControlSettings.Read(root);
        }
        catch (TenancyException refusal)
        {
            context.Output.Error(refusal.Message);
            return CommandExitCodes.Invalid;
        }

        var services = CreateServices(settings);
        await using var servicesLifetime = services.ConfigureAwait(false);
        var scope = services.CreateAsyncScope();
        await using var scopeLifetime = scope.ConfigureAwait(false);
        return await ((ConsoleCommand)scope.ServiceProvider.GetRequiredService(type)).ExecuteAsync(context).ConfigureAwait(false);
    }
}
