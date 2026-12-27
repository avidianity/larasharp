using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Registers the part that creates, lists, drains and retires cells.</summary>
internal sealed class CellsPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } =
        [typeof(CellCreateCommand), typeof(CellListCommand), typeof(CellDrainCommand), typeof(CellRetireCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<CellServers>();
        services.AddSingleton<CellLogins>();
        services.AddSingleton<CellRemoval>();
        services.AddSingleton<CreateCellCheck>();
        services.AddSingleton<CreateCellAction>();
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<CreateCellAction>());
        services.AddSingleton<DrainCellAction>();
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<DrainCellAction>());
        services.AddSingleton<RetireCellAction>();
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<RetireCellAction>());
        services.AddScoped<CellCreateCommand>();
        services.AddScoped<CellListCommand>();
        services.AddScoped<CellDrainCommand>();
        services.AddScoped<CellRetireCommand>();
    }
}
