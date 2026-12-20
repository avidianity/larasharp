using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Middleware;

namespace Larasharp.Tests.Support.Queue;

internal sealed class GuardedJob : Job
{
    public required string Name { get; init; }

    public bool Overlap { get; init; }

    protected internal override int? Tries => 0;

    protected internal override IReadOnlyList<IJobMiddleware> Middleware() =>
        Overlap ? [new WithoutOverlapping("shared") { ReleaseAfter = TimeSpan.FromSeconds(7) }] : [new RateLimited("shared", 1, TimeSpan.FromMinutes(1))];

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var journal = Journals.Of(context);
        journal.Add(Name);
        if (Name == "holder")
        {
            journal.Started.TrySetResult();
            await journal.Never.Task.ConfigureAwait(false);
        }
    }
}
