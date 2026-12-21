using Larasharp.Framework.Scheduling.Events;

namespace Larasharp.Framework.Scheduling.Contracts;

/// <summary>Observes scheduled task lifecycle transitions, matching Laravel's scheduling events.</summary>
public interface IScheduleObserver
{
    /// <summary>Called immediately before a due task runs or dispatches.</summary>
    Task OnTaskStartingAsync(ScheduledTaskStartingEvent starting, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called after a due task succeeds.</summary>
    Task OnTaskFinishedAsync(ScheduledTaskFinishedEvent finished, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when a due task is skipped by a guard or lock.</summary>
    Task OnTaskSkippedAsync(ScheduledTaskSkippedEvent skipped, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when a due task fails with an exception.</summary>
    Task OnTaskFailedAsync(ScheduledTaskFailedEvent failed, CancellationToken cancellationToken) => Task.CompletedTask;
}
