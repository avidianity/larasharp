using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Queue;

internal sealed class ControlJob : Job
{
    public bool Restart { get; init; }

    public bool Shutdown { get; init; }

    public bool ReleaseOnce { get; init; }

    public bool FailItself { get; init; }

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var journal = Journals.Of(context);
        journal.Add($"control:{context.Attempts}");
        if (Restart)
            await ((QueueManager)context.Services!.GetService(typeof(QueueManager))!).RestartWorkersAsync(cancellationToken).ConfigureAwait(false);
        if (Shutdown)
            await journal.Shutdown.CancelAsync().ConfigureAwait(false);
        if (ReleaseOnce && context.Attempts == 1)
            context.Release(TimeSpan.FromSeconds(30));
        if (FailItself)
            context.Fail(new InvalidOperationException("gave up"));
        if (await context.BatchCancelledAsync(cancellationToken).ConfigureAwait(false))
            journal.Add("batch-cancelled");
    }

    public string? FailureKey { get; init; }

    protected internal override string? UniqueId => FailureKey;

    public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken) =>
        FailureKey is null ? Task.CompletedTask : throw new InvalidOperationException("hook failed");
}
