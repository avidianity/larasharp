using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Discover application commands without starting a host just to display help.</summary>
/// <param name="application">The assembly that is searched for commands.</param>
/// <param name="packageCommands">The commands of the installed packages.</param>
/// <param name="frameworkCommands">The commands of the framework. They are not commands of the application, also when it searches an assembly of the framework.</param>
public sealed class ConsoleServiceProvider(
    Assembly application, IEnumerable<CommandEntry>? packageCommands = null, IEnumerable<CommandEntry>? frameworkCommands = null) : IServiceProviderModule
{
    public IEnumerable<CommandEntry> CommandEntries => CommandEntry.In(application)
        .Concat(packageCommands ?? [])
        .Except(frameworkCommands ?? [])
        .OrderBy(command => command.Type.FullName, StringComparer.Ordinal);

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(ConsoleTelemetry.SourceName);
        var commands = CommandEntries.ToArray();
        foreach (var command in commands)
            services.TryAddScoped(command.Type);
        services.TryAddSingleton(_ => new ConsoleCommandRunner(commands.Select(static command => command.Type)));
        services.TryAddScoped<ICommandDispatcher, ConsoleCommandDispatcher>();
    }
}
