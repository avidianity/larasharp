using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Commands;
using Larasharp.Framework.Scheduling.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Scheduling;

/// <summary>Shares the schedule across request and worker scopes.</summary>
public sealed class SchedulingServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } =
    [
        typeof(ScheduleListCommand),
        typeof(ScheduleRunCommand),
        typeof(ScheduleWorkCommand),
        typeof(ScheduleClearCacheCommand),
        typeof(ScheduleTestCommand),
        typeof(ScheduleInterruptCommand),
    ];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(SchedulingTelemetry.SourceName);
        services.TryAddSingleton<Schedule>();
        services.AddScoped<Scheduler>();
        services.TryAddSingleton<IScheduledCommandRunner, ScheduledCommandRunner>();
    }
}
