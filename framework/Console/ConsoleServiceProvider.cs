using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Discover application commands without starting a host just to display help.</summary>
public sealed class ConsoleServiceProvider(Assembly application, IEnumerable<Type>? packageCommands = null) : IServiceProviderModule
{
    public IEnumerable<Type> CommandTypes => application.GetTypes()
        .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters
            && type.IsAssignableTo(typeof(ICommand)) && type.IsDefined(typeof(CommandSignatureAttribute), inherit: false))
        .Concat(packageCommands ?? [])
        .Distinct()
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
