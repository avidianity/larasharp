using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Queue;

internal sealed class UniqueJob : Job
{
    public required string Key { get; init; }

    protected internal override string? UniqueId => Key;

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        Journals.Of(context).Add($"unique:{Key}");
        return Task.CompletedTask;
    }
}
