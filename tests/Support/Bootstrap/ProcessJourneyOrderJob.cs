using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed class ProcessJourneyOrderJob : Job
{
    public string Reference { get; init; } = string.Empty;

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}
