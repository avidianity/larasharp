using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Resolvers;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy;

/// <summary>Runs each job in the tenant that dispatched it, after a new look at the state of that tenant.</summary>
internal sealed partial class TenantJobs(
    TenancyManager tenancy, TenantVisits visits, TenantLookup lookup, ILogger<TenantJobs> logger) : IJobIsolation
{
    private static readonly TimeSpan PostponeDelay = TimeSpan.FromSeconds(30);

    public async Task RunAsync(string? scope, Func<JobAdmission, Task> attempt, CancellationToken cancellationToken)
    {
        var (tenant, admission) = scope is null
            ? (null, JobAdmission.Granted)
            : await AdmitAsync(scope, cancellationToken).ConfigureAwait(false);
        if (tenant is not null)
        {
            if (await visits.TryRunAsync(tenant, () => RunAsync(tenant, admission)).ConfigureAwait(false))
                return;
            admission = JobAdmission.Postponed(visits.Refusal(tenant), PostponeDelay, isInScope: false);
        }

        await RunAsync(null, admission).ConfigureAwait(false);

        Task RunAsync(Tenant? current, JobAdmission decision) => tenancy.RunJobAsync(current, async () =>
        {
            await attempt(decision).ConfigureAwait(false);
            return true;
        });
    }

    /// <summary>The central rows of a tenant belong to its work, also when an operator changes them.</summary>
    async Task<Exception?> IJobIsolation.TryChangeAsync(string? scope, Func<Task> change, CancellationToken cancellationToken)
    {
        if (visits.IsAlwaysOpen
            || !Guid.TryParseExact(scope, "D", out var id)
            || await lookup.ByIdAsync(id, cancellationToken).ConfigureAwait(false) is not { } tenant)
        {
            await change().ConfigureAwait(false);
            return null;
        }

        return await visits.TryRunAsync(tenant, change).ConfigureAwait(false) ? null : visits.Refusal(tenant);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed lookup must not cost the job an attempt.")]
    private async Task<(Tenant? Tenant, JobAdmission Admission)> AdmitAsync(string scope, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(scope, "D", out var id))
            return Unknown(scope);
        try
        {
            return await lookup.ByIdAsync(id, cancellationToken).ConfigureAwait(false) is { } tenant ? (tenant, Admit(tenant)) : Unknown(scope);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogLookupFailed(logger, scope, error);
            return (null, JobAdmission.Postponed(error, PostponeDelay, isInScope: false));
        }
    }

    private static (Tenant? Tenant, JobAdmission Admission) Unknown(string scope) =>
        (null, JobAdmission.Refused(new TenantUnavailableException($"The job belongs to tenant '{scope}', which does not exist."), isInScope: false));

    /// <summary>A tenant that is not ready yet runs only the jobs that its own seeder runs at once.</summary>
    private JobAdmission Admit(Tenant tenant) => tenant.Status switch
    {
        TenantStatus.Active => JobAdmission.Granted,
        TenantStatus.Provisioning when tenancy.Current?.Id == tenant.Id => JobAdmission.Granted,
        TenantStatus.Closed => JobAdmission.Refused(Unavailable(tenant), isInScope: true),
        _ => JobAdmission.Postponed(Unavailable(tenant), PostponeDelay, isInScope: true),
    };

    private static TenantUnavailableException Unavailable(Tenant tenant) =>
        new($"The job belongs to tenant '{tenant.Code}', which is {Tenant.StatusToString(tenant.Status)}.");

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not look up tenant {Tenant} of a job, so the job waits.")]
    private static partial void LogLookupFailed(ILogger logger, string tenant, Exception exception);
}
