namespace Larasharp.Framework.Scheduling;

/// <summary>Says whether an isolation scope runs scheduled tasks.</summary>
internal enum ScheduleScopeState
{
    /// <summary>The scope runs no tasks, and tasks that are due now are skipped.</summary>
    Inactive,

    /// <summary>The scope runs its tasks.</summary>
    Active,

    /// <summary>The scope waits for a short time, and tasks that are due now run after it.</summary>
    Held,
}
