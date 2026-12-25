using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Tests.Support.Queue;

/// <summary>Runs the jobs of every isolation scope.</summary>
internal sealed class AdmittedJobs : IJobIsolation
{
    public Task RunAsync(string? scope, Func<JobAdmission, Task> attempt, CancellationToken cancellationToken) => attempt(JobAdmission.Granted);
}
