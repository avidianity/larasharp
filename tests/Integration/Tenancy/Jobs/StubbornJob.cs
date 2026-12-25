using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Ignores its cancellation, so its code still runs after the worker gave up on it.</summary>
internal sealed class StubbornJob : Job
{
    protected internal override TimeSpan? Timeout => TimeSpan.FromSeconds(10);

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var journal = context!.Services!.GetRequiredService<Journal>();
        journal.Started.TrySetResult();
        await journal.Never.Task.ConfigureAwait(false);
    }
}
