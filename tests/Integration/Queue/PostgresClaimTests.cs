using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

[Trait("Category", "Integration")]
public sealed class PostgresClaimTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task ClaimUsesBothIndexesWithTwoHundredThousandWaitingJobs() => Harness.RunAsync(Harness.Database, async harness =>
    {
        var source = harness.DataSource!;
        var seed = source.CreateCommand("""
            insert into framework.jobs (queue, payload, attempts, reserved_at, available_at, created_at)
            select 'default', '{}', 0, case when n % 2 = 0 then clock_timestamp() end,
                   clock_timestamp() + interval '1 hour', clock_timestamp()
            from generate_series(1, 200000) n;
            analyze framework.jobs;
            """);
        await using (seed.ConfigureAwait(true))
            await seed.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        var sql = DatabaseQueueServiceProvider.Files.Single(files => files.Driver == "pgsql").Read("queue_pop");
        var explain = source.CreateCommand("explain " + sql);
        await using var lifetime = explain.ConfigureAwait(true);
        explain.Parameters.AddWithValue("queue", "default");
        explain.Parameters.AddWithValue("retry", 600000L);
        var reader = await explain.ExecuteReaderAsync(Token).ConfigureAwait(true);
        await using var rows = reader.ConfigureAwait(true);
        var plan = new List<string>();
        while (await reader.ReadAsync(Token).ConfigureAwait(true))
            plan.Add(reader.GetString(0));
        Assert.Contains(plan, line => line.Contains("jobs_queue_reserved", StringComparison.Ordinal));
        Assert.Contains(plan, line => line.Contains("jobs_queue_available", StringComparison.Ordinal));
    });

    [Fact]
    public Task WaitingForTableLockDoesNotShortenReservation() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var source = harness.DataSource!;
        var driver = queue.Connection(null).Driver;
        await queue.DispatchAsync(new RecordJob { Name = "held" }, Token).ConfigureAwait(true);
        var connection = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
        await using var lifetime = connection.ConfigureAwait(true);
        var transaction = await connection.BeginTransactionAsync(Token).ConfigureAwait(true);
        await using var scope = transaction.ConfigureAwait(true);
        var command = connection.CreateCommand();
        await using var statement = command.ConfigureAwait(true);
        command.CommandText = "lock table framework.jobs in access exclusive mode";
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        var retry = TimeSpan.FromSeconds(1);
        var claim = driver.PopAsync(["default"], retry, Token);
        command.CommandText = "select exists(select from pg_locks where relation = 'framework.jobs'::regclass and not granted)";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (await command.ExecuteScalarAsync(limit.Token).ConfigureAwait(true) is not true)
            await Task.Delay(20, limit.Token).ConfigureAwait(true);
        await Task.Delay(1100, Token).ConfigureAwait(true);
        await transaction.CommitAsync(Token).ConfigureAwait(true);
        Assert.NotNull(await claim.ConfigureAwait(true));
        Assert.Null(await driver.PopAsync(["default"], retry, Token).ConfigureAwait(true));
    });
}
