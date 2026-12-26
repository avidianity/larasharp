using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Discover application commands without starting a host just to display help.</summary>
/// <param name="application">The assembly that is searched for commands.</param>
/// <param name="packageCommands">The commands of the installed packages.</param>
/// <param name="frameworkCommands">The commands of the framework. They are not commands of the application, also when it searches an assembly of the framework.</param>
public sealed class ConsoleServiceProvider(
    Assembly application, IEnumerable<Type>? packageCommands = null, IEnumerable<Type>? frameworkCommands = null) : IServiceProviderModule
{
    public IEnumerable<Type> CommandTypes => application.GetTypes()
        .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters
            && type.IsAssignableTo(typeof(ICommand)) && type.IsDefined(typeof(CommandSignatureAttribute), inherit: false))
        .Concat(packageCommands ?? [])
        .Except(frameworkCommands ?? [])
        .OrderBy(type => type.FullName, StringComparer.Ordinal);

    public void Register(IServiceCollection services)
    {
        var types = CommandTypes.ToArray();
        foreach (var type in types)
            services.TryAddScoped(type);
        services.TryAddSingleton(_ => new ConsoleCommandRunner(types));
        services.TryAddSingleton<IScheduledCommandRunner>(sp => sp.GetRequiredService<ConsoleCommandRunner>());
        services.TryAddScoped<ICommandDispatcher, ConsoleCommandDispatcher>();
    }
}
