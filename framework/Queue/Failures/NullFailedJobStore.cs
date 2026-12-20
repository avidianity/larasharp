using Larasharp.Framework.Queue.Contracts;
namespace Larasharp.Framework.Queue.Failures;

/// <summary>Discards failed jobs, like Laravel's <c>null</c> failed driver.</summary>
public sealed class NullFailedJobStore : IFailedJobStore
{
    /// <inheritdoc />
    public Task LogAsync(FailedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FailedJob>>([]);

    /// <inheritdoc />
    public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) => Task.FromResult(0);

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => Task.FromResult(0);
}
