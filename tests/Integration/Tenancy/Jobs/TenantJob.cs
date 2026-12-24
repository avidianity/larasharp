using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Writes its name to the journal and to the database of its tenant.</summary>
internal sealed class TenantJob : Job
{
    public required string Name { get; init; }

    /// <summary>Gets how many runs fail before one succeeds.</summary>
    public int Failures { get; init; }

    public bool Hangs { get; init; }

    public int MaxTries { get; init; } = 1;

    public string? Unique { get; init; }

    protected internal override int? Tries => MaxTries;

    protected internal override int? MaxExceptions => MaxTries;

    protected internal override TimeSpan? Timeout => TimeSpan.FromSeconds(10);

    protected internal override string? UniqueId => Unique;

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var services = context.Services!;
        var journal = services.GetRequiredService<Journal>();
        var entry = $"{TenantJobEvents.Tenant(services)}:{Name}:{context.Attempts}";
        journal.Add(entry);
        if (services.GetRequiredService<ITenancy>().Current is not null)
            await services.GetRequiredService<IDatabaseConnection>()
                .ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {Name})", cancellationToken).ConfigureAwait(false);
        if (Hangs)
        {
            journal.Started.TrySetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        if (journal.Entries.Count(item => item.StartsWith($"{TenantJobEvents.Tenant(services)}:{Name}:", StringComparison.Ordinal)) <= Failures)
            throw new InvalidOperationException($"{Name} broke");
    }

    public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
    {
        var services = context!.Services!;
        services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:failed {Name}");
        return Task.CompletedTask;
    }
}
