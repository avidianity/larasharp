using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>A part of the control tool with one command and one action, registered like the real ones.</summary>
internal sealed class DrainPart(
    Func<string, OperationRun, CancellationToken, Task> work, Func<OperationRun, Task>? undo = null) : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(DrainCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddSingleton(new DrainAction(work, undo ?? (static _ => throw new InvalidOperationException("Nothing must be undone."))));
        services.AddSingleton<OperationHandler>(static provider => provider.GetRequiredService<DrainAction>());
        services.AddScoped<DrainCommand>();
    }
}
