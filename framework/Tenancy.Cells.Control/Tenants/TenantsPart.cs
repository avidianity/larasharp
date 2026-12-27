using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>Registers the part that creates tenants.</summary>
internal sealed class TenantsPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(NewTenantCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<NewTenantDatabase>();
        services.AddSingleton<NewTenantCheck>();
        services.AddSingleton<NewTenantAction>();
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<NewTenantAction>());
        services.AddScoped<NewTenantCommand>();
    }
}
