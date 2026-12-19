using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Queue;

internal sealed class FlakyJob : Job
{
    public required string Name { get; init; }

    public int SucceedOnAttempt { get; init; } = int.MaxValue;

    public int MaxTries { get; init; } = 3;

    public int[] Delays { get; init; } = [10, 20];

    public bool Deadline { get; init; }

    protected internal override int? Tries => MaxTries;

    protected internal override IReadOnlyList<TimeSpan>? Backoff => [.. Delays.Select(seconds => TimeSpan.FromSeconds(seconds))];

    protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now) => Deadline ? now.AddMinutes(2) : null;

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
