using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Registers the part that checks the central database and the tenant databases.</summary>
internal sealed class ServersPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(ServerCheckCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<DatabaseServerCheck>();
        services.AddSingleton<ServerCheck>();
        services.AddScoped<ServerCheckCommand>();
    }
}
