using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy;

/// <summary>Runs the operations of all other parts, one at a time.</summary>
internal sealed class OperationsPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(ControlWorkCommand), typeof(OperationRetryCommand), typeof(OperationCancelCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<OperationWorker>();
        services.AddSingleton<OperationConsole>();
        services.AddScoped<ControlWorkCommand>();
        services.AddScoped<OperationRetryCommand>();
        services.AddScoped<OperationCancelCommand>();
    }
}
