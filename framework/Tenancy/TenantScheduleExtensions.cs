using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Tenancy;

/// <summary>Schedules tasks for each tenant.</summary>
public static class TenantScheduleExtensions
{
    /// <summary>Runs the task once for each active tenant, inside that tenant and with its own locks.</summary>
    /// <remarks>The time expression uses the time zone of the tenant, unless the task sets one with <c>Timezone</c>.</remarks>
    public static ScheduledJob PerTenant(this ScheduledJob task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.CommandName is { } command && CentralCommands.Contains(command)
            ? throw new InvalidOperationException($"'{command}' works on the central application, so it cannot be scheduled for each tenant.")
            : task.InEachScope();
    }
}
