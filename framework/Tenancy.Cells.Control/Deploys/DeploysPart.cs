using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Registers the part that brings a new version to a cell.</summary>
internal sealed class DeploysPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(CellCheckCommand), typeof(CellSwitchCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<MigrationReader>();
        services.AddSingleton<PendingMigrations>();
        services.AddSingleton<CellCheck>();
        services.AddSingleton<SwitchCellAction>();
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<SwitchCellAction>());
        services.AddScoped<CellCheckCommand>();
        services.AddScoped<CellSwitchCommand>();
    }
}
