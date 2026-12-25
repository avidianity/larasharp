namespace Larasharp.Framework.Tenancy.Processes;

/// <summary>What another process can still do after a change of the routing.</summary>
internal enum ProcessStanding
{
    /// <summary>It uses the change, and has no running work of the tenant.</summary>
    Confirmed,

    /// <summary>It is alive, and did not confirm the change yet.</summary>
    Waiting,

    /// <summary>It takes no new work any more, but older work can still run. A router in this state sends no requests.</summary>
    Silent,

    /// <summary>It is silent for so long that it counts as ended. Tell the operator which process this is.</summary>
    Ended,
}
