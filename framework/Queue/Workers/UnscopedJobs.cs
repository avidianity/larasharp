using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Workers;

/// <summary>Runs jobs in an application without isolation scopes, and refuses jobs that need one.</summary>
internal sealed class UnscopedJobs : IJobIsolation
{
    public Task RunAsync(string? scope, Func<JobAdmission, Task> attempt, CancellationToken cancellationToken) =>
        attempt(scope is null
            ? JobAdmission.Granted
            : JobAdmission.Refused(
                new InvalidOperationException($"The job belongs to the isolation scope '{scope}', but this application has no {nameof(IJobIsolation)} service."),
                isInScope: false));
}
