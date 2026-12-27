using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>Registers the part that moves tenants between cells.</summary>
internal sealed class MovesPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(MoveTenantCommand), typeof(DropCopyCommand), typeof(TakeJobsCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<MoveTenantAction>());
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<DropCopyAction>());
        services.AddSingleton<MoveTenantAction>();
        services.AddSingleton<DropCopyAction>();
        services.AddScoped<MoveTenantCommand>();
        services.AddScoped<DropCopyCommand>();
        services.AddScoped<TakeJobsCommand>();
        services.AddSingleton<ForwardRoute>();
        services.AddSingleton<BackRoute>();
        services.AddSingleton<MoveCheck>();
        services.AddSingleton<MoveDatabases>();
    }
}
