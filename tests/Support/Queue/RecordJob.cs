using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Queue;

internal sealed class RecordJob : Job
{
    public required string Name { get; init; }

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"{Name}:{context.Attempts}");
        return Task.CompletedTask;
    }
}
