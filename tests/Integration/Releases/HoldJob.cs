using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Holds a worker for a while, and records its start and its end.</summary>
internal sealed class HoldJob : Job
{
    public required string Name { get; init; }

    public int Milliseconds { get; init; }

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var release = context.Services!.GetRequiredService<Release>();
        release.Record($"start {Name} {context.Attempts}");
        await Task.Delay(Milliseconds, cancellationToken).ConfigureAwait(false);
        release.Record($"end {Name}");
    }
}
