using Larasharp.Framework.Support;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Queue;

internal sealed class SlowJob : Job
{
    public bool Cooperative { get; init; } = true;

    public bool FailFast { get; init; }

    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(5);

    protected internal override TimeSpan? Timeout => Limit;

    protected internal override bool FailOnTimeout => FailFast;

    protected internal override int? Tries => 3;

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var journal = Journals.Of(context);
        journal.Add($"slow:{context.Attempts}");
        if (context.Services?.GetService(typeof(Clock)) is Clock clock)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            cancellationToken.ThrowIfCancellationRequested();
        }
        journal.Started.TrySetResult();
        if (Cooperative)
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        else
            await journal.Never.Task.ConfigureAwait(false);
    }
}
