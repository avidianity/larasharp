using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>Lists the commands of all parts. The settings are read only when a command runs, so the list works without them.</summary>
internal sealed class ControlCommands(string root, IReadOnlyList<IServiceProviderModule> parts)
{
    internal CommandRegistry CreateRegistry()
    {
        var registry = CommandRegistry.Create(root, source: false);
        foreach (var command in parts.OfType<ICommandProvider>().SelectMany(static part => part.Commands))
        {
            var signature = command.Signature;
            registry.Register(
                signature.Signature,
                signature.Description,
                context => RunAsync(command.Type, context),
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
            provider.GetRequiredService<ControlSettings>().Central));
        services.AddSingleton<ControlDatabase>();
        foreach (var part in parts)
            part.Register(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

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
