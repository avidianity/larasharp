using Larasharp.Framework.Queue.Contracts;
using System.Text.Json;

namespace Larasharp.Framework.Queue.Commands;

internal static class QueueRetryCommands
{
    internal static async Task<int> RetryAsync(
        QueueManager queue, IReadOnlyList<string> ids, string? queueName, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var filterQueue = string.IsNullOrWhiteSpace(queueName) ? null : queueName.Trim();
        if (ids.Count == 0)
        {
            if (filterQueue is not null)
                return await RetryAllAsync(queue, filterQueue, output, error, cancellationToken).ConfigureAwait(false);
            await WriteLineAsync(error, "No failed job IDs specified.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        if (ids is ["all"])
            return await RetryAllAsync(queue, filterQueue, output, error, cancellationToken).ConfigureAwait(false);
        var code = 0;
        var seen = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (!await RetryIdAsync(queue, id, filterQueue, seen, output, error, cancellationToken).ConfigureAwait(false))
                code = 1;
        }
        return code;
    }

    internal static bool TryConnection(QueueManager queue, string? name, out QueueConnection connection)
    {
        try
        {
            connection = queue.Connection(name);
            return true;
        }
        catch (ArgumentException)
        {
            connection = null!;
            return false;
        }
    }

    private static async Task<int> RetryAllAsync(
        QueueManager queue, string? queueName, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var all = await queue.Failed.ListAsync(null, cancellationToken).ConfigureAwait(false);
        var found = FilterByQueue(all, queueName);
        if (found.Count == 0)
        {
            var message = queueName is null ? "No retryable failed jobs found." : $"No retryable failed jobs found on queue [{queueName}].";
            await WriteLineAsync(error, message, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var code = 0;
        foreach (var job in found)
        {
            if (!await RetryInScopeAsync(queue, job, output, error, cancellationToken).ConfigureAwait(false))
                code = 1;
        }
        return code;
    }

    private static async Task<bool> RetryIdAsync(
        QueueManager queue, string id, string? queueName, HashSet<Guid> seen, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var parsed))
        {
            await WriteLineAsync(error, $"Invalid failed job ID [{id}].", cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (!seen.Add(parsed))
            return true;
        var all = await queue.Failed.ListAsync(parsed, cancellationToken).ConfigureAwait(false);
        var found = FilterByQueue(all, queueName);
        if (found.Count == 0)
        {
            var message = queueName is null
                ? $"Unable to find failed job with ID [{parsed}]."
                : $"Unable to find failed job with ID [{parsed}] on queue [{queueName}].";
            await WriteLineAsync(error, message, cancellationToken).ConfigureAwait(false);
            return false;
        }
        var ok = true;
        foreach (var job in found)
        {
            if (!await RetryInScopeAsync(queue, job, output, error, cancellationToken).ConfigureAwait(false))
                ok = false;
        }
        return ok;
    }

    private static async Task<bool> RetryInScopeAsync(
        QueueManager queue, FailedJob job, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var retried = false;
        var refusal = await queue.Runtime.TryChangeAsync(
            job.Payload,
            async () => retried = await RetryOneAsync(queue, job, output, error, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
            await WriteLineAsync(error, $"Unable to retry failed job with ID [{job.Id}]: {refusal.Message}", cancellationToken).ConfigureAwait(false);
        return retried;
    }

    private static async Task<bool> RetryOneAsync(
        QueueManager queue, FailedJob job, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (!TryConnection(queue, job.Connection, out var connection))
        {
            await WriteLineAsync(error, $"Unable to retry failed job with ID [{job.Id}]. {QueueOptions.Unknown(job.Connection, queue.ConnectionNames).Message}", cancellationToken).ConfigureAwait(false);
            return false;
        }
        var payload = job.Payload with { Attempts = 0, Exceptions = 0, RetryUntil = RefreshRetryUntil(queue, job.Payload) };
        var lockedOverlap = false;
        if (payload.Overlap is { } overlap)
        {
            if (!await queue.Runtime.Atomics.LockAsync(overlap.Key, overlap.Owner, overlap.Ttl, cancellationToken).ConfigureAwait(false))
            {
                await WriteLineAsync(error, $"Unable to retry failed job with ID [{job.Id}] because an overlap lock is already held.", cancellationToken).ConfigureAwait(false);
                return false;
            }
            lockedOverlap = true;
        }
        var pushed = queue.Failed.SharesTransaction(connection.Driver)
            ? await PushAndForgetTransactionalAsync(queue, job.Id, payload, connection, lockedOverlap, cancellationToken).ConfigureAwait(false)
            : await PushAndForgetDirectAsync(queue, job.Id, payload, connection, lockedOverlap, cancellationToken).ConfigureAwait(false);
        if (!pushed)
        {
            await WriteLineAsync(error, $"Unable to retry failed job with ID [{job.Id}] because a unique lock is already held.", cancellationToken).ConfigureAwait(false);
            return false;
        }
        await WriteLineAsync(output, $"Retrying {job.Id}.", cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> PushAndForgetTransactionalAsync(
        QueueManager queue, Guid jobId, JobPayload payload, QueueConnection connection, bool lockedOverlap, CancellationToken cancellationToken)
    {
        var pushed = false;
        try
        {
            await queue.Failed.RunInTransactionAsync(async token =>
            {
                pushed = await queue.PushAsync(payload, connection, TimeSpan.Zero, token).ConfigureAwait(false);
                if (pushed)
                    await queue.Failed.ForgetAsync(jobId, token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            var unlockUnique = pushed && !queue.LockRollsBack(connection, failure) ? payload.Unique : null;
            await queue.UnlockAllAsync(CancellationToken.None, unlockUnique, lockedOverlap ? payload.Overlap : null).ConfigureAwait(false);
            throw;
        }
        if (!pushed && lockedOverlap)
            await queue.UnlockAllAsync(CancellationToken.None, payload.Overlap).ConfigureAwait(false);
        return pushed;
    }

    private static async Task<bool> PushAndForgetDirectAsync(
        QueueManager queue, Guid jobId, JobPayload payload, QueueConnection connection, bool lockedOverlap, CancellationToken cancellationToken)
    {
        var pushed = false;
        try
        {
            pushed = await queue.PushAsync(payload, connection, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (lockedOverlap && !pushed)
                await queue.UnlockAllAsync(CancellationToken.None, payload.Overlap).ConfigureAwait(false);
        }
        if (pushed)
            await queue.Failed.ForgetAsync(jobId, cancellationToken).ConfigureAwait(false);
        return pushed;
    }

    private static IReadOnlyList<FailedJob> FilterByQueue(IReadOnlyList<FailedJob> jobs, string? queueName) =>
        queueName is null ? jobs : [.. jobs.Where(job => string.Equals(job.Queue, queueName, StringComparison.Ordinal))];

    private static DateTimeOffset? RefreshRetryUntil(QueueManager queue, JobPayload payload)
    {
        var now = queue.Runtime.Time.GetUtcNow();
        try
        {
            if (queue.Runtime.Registry.Deserialize(payload.Job, payload.Data) is Job job)
                return job.RetryUntil(now, queue.Runtime.Registry);
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or JsonException)
        {
            // Keep existing RetryUntil if the job type cannot be resolved or deserialized.
        }
        return payload.RetryUntil;
    }

    private static Task WriteLineAsync(TextWriter writer, string text, CancellationToken cancellationToken) =>
        writer.WriteLineAsync(Console.ConsoleText.SingleLine(text).AsMemory(), cancellationToken);
}
