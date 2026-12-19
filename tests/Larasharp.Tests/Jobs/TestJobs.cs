using Larasharp.Platform.Jobs;

namespace Larasharp.Tests.Jobs;

internal static class Journals
{
    public static Journal Of(JobContext context) => (Journal)context.Services!.GetService(typeof(Journal))!;
}

internal sealed class RecordJob : Job
{
    public required string Name { get; init; }

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"{Name}:{context.Attempts}");
        return Task.CompletedTask;
    }
}

internal sealed class FlakyJob : Job
{
    public required string Name { get; init; }

    public int SucceedOnAttempt { get; init; } = int.MaxValue;

    public int MaxTries { get; init; } = 3;

    public int[] Delays { get; init; } = [10, 20];

    public bool Deadline { get; init; }

    protected override int? Tries => MaxTries;

    protected override IReadOnlyList<TimeSpan>? Backoff => [.. Delays.Select(seconds => TimeSpan.FromSeconds(seconds))];

    protected override DateTimeOffset? RetryUntil(DateTimeOffset now) => Deadline ? now.AddMinutes(2) : null;

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"{Name}:{context.Attempts}");
        if (context.Attempts < SucceedOnAttempt)
            throw new InvalidOperationException($"{Name} broke");
        return Task.CompletedTask;
    }

    public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Journals.Of(context!).Add($"failed:{Name}:{exception.Message}");
        return Task.CompletedTask;
    }
}

internal sealed class SlowJob : Job
{
    public bool Cooperative { get; init; } = true;

    public bool FailFast { get; init; }

    protected override TimeSpan? Timeout => TimeSpan.FromSeconds(5);

    protected override bool FailOnTimeout => FailFast;

    protected override int? Tries => 3;

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var journal = Journals.Of(context);
        journal.Add($"slow:{context.Attempts}");
        if (context.Services?.GetService(typeof(ManualClock)) is ManualClock clock)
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

internal sealed class UniqueJob : Job
{
    public required string Key { get; init; }

    protected override string? UniqueId => Key;

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"unique:{Key}");
        return Task.CompletedTask;
    }
}

internal sealed class GuardedJob : Job
{
    public required string Name { get; init; }

    public bool Overlap { get; init; }

    protected override int? Tries => 0;

    protected override IReadOnlyList<IJobMiddleware> Middleware() =>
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

internal sealed class ThrottledJob : Job
{
    protected override int? Tries => 0;

    protected override IReadOnlyList<IJobMiddleware> Middleware() =>
        [new ThrottlesExceptions("api", 2, TimeSpan.FromMinutes(5))];

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"throttled:{context.Attempts}");
        throw new InvalidOperationException("remote down");
    }
}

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
}
