using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using System.Collections;
using System.Data.Common;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class DatabaseHardeningTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StickyRoutingPersistsAcrossAsyncHelpersWithinScopeAndIsolatesOtherScopes()
    {
        using var writeSource = new FakeDbDataSource("write") { ScalarProvider = _ => 22 };
        using var readSource = new FakeDbDataSource("read") { ScalarProvider = _ => 11 };
        var provider = await BuildScopedProviderAsync(writeSource, readSource, enableHealthCheck: false).ConfigureAwait(true);
        await using var providerLifetime = provider.ConfigureAwait(true);

        using (var scopeA = provider.CreateScope())
        {
            var dbA = scopeA.ServiceProvider.GetRequiredService<IDatabaseConnection>();
            Assert.Equal(11, await dbA.ScalarAsync<int>($"select {1}", Token).ConfigureAwait(true));
            await WriteInAsyncHelperAsync(dbA).ConfigureAwait(true);
            Assert.Equal(22, await dbA.ScalarAsync<int>($"select {2}", Token).ConfigureAwait(true));
        }

        Assert.False(writeSource.Disposed);
        Assert.False(readSource.Disposed);

        using (var scopeB = provider.CreateScope())
        {
            var dbB = scopeB.ServiceProvider.GetRequiredService<IDatabaseConnection>();
            Assert.Equal(11, await dbB.ScalarAsync<int>($"select {3}", Token).ConfigureAwait(true));
        }
    }

    [Fact]
    public async Task HealthCheckProbesWriteSourceAndValidatesScopes()
    {
        using var writeSource = new FakeDbDataSource("write") { ScalarProvider = _ => 1 };
        using var readSource = new FakeDbDataSource("read") { FailureProvider = _ => new IOException("replica offline") };
        var provider = await BuildScopedProviderAsync(writeSource, readSource, enableHealthCheck: true).ConfigureAwait(true);
        await using var providerLifetime = provider.ConfigureAwait(true);

        var health = provider.GetRequiredService<HealthCheckService>();
        var report = await health.CheckHealthAsync(Token).ConfigureAwait(true);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Single(writeSource.ExecutedSql);
        Assert.Empty(readSource.ExecutedSql);
    }

    private static async Task<ServiceProvider> BuildScopedProviderAsync(
        FakeDbDataSource writeSource,
        FakeDbDataSource readSource,
        bool enableHealthCheck)
    {
        var driver = new FakeDbDataSource.FakeDriver((_, useReadReplica) => useReadReplica ? readSource : writeSource);
        using var fixture = new Fixture();
        var env = (await File.ReadAllTextAsync(fixture.PathName, Token).ConfigureAwait(false))
            + "\nDB_CONNECTION=fake\nDB_HOST=primary.local\nDB_READ_HOSTS=replica.local\nDB_PORT=5432\nDB_DATABASE=app\nDB_USERNAME=app\nDB_PASSWORD=secret-pass\nDB_STICKY=true\n";
        if (enableHealthCheck)
            env = env.Replace("CACHE_STORE=array", "CACHE_STORE=database", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, env, Token).ConfigureAwait(false);

        var services = new ServiceCollection();
        services.AddLogging();
        new ConfigurationServiceProvider(ApplicationOptions.Load(fixture.PathName)).Register(services);
        services.AddKeyedSingleton<IDatabaseDriver>("fake", driver);
        new DatabaseServiceProvider().Register(services);
        if (enableHealthCheck)
            new Larasharp.Framework.Cache.DatabaseCacheServiceProvider().Register(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [Fact]
    public async Task DisposesDataSourcesCreatedDuringConcurrentManagerDisposal()
    {
        using var buildStarted = new ManualResetEventSlim(false);
        using var allowFinish = new ManualResetEventSlim(false);
        using var writeSource = new FakeDbDataSource("late-write");
        using var readSource = new FakeDbDataSource("late-read");
        var driver = new FakeDbDataSource.FakeDriver((_, useReadReplica) =>
        {
            if (!useReadReplica)
            {
                buildStarted.Set();
                Assert.True(allowFinish.Wait(TimeSpan.FromSeconds(60)));
                return writeSource;
            }
            return readSource;
        });

        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["fake"] = driver },
            new FakeConnectionOptions("default", HasReader: true));
        await using var managerLifetime = manager.ConfigureAwait(true);

        var connectTask = Task.Run(() => manager.Connection(), Token);
        Assert.True(buildStarted.Wait(TimeSpan.FromSeconds(60), Token));

        var disposeTask = Task.Run(() => manager.DisposeAsync().AsTask(), Token);
        var deadline = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(deadline) < TimeSpan.FromSeconds(60))
        {
            try
            {
                manager.AddConnection(new FakeConnectionOptions("probe-" + Guid.NewGuid().ToString("N")));
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            await Task.Delay(5, Token).ConfigureAwait(true);
        }

        allowFinish.Set();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connectTask).ConfigureAwait(true);
        await disposeTask.ConfigureAwait(true);
        Assert.True(writeSource.Disposed);
        Assert.True(readSource.Disposed);
    }

    [Fact]
    public async Task IsolatesQueryListenerAndObserverExceptionsWithoutMaskingDbErrors()
    {
        using var source = new FakeDbDataSource("iso") { ScalarProvider = _ => 7 };
        var driver = new FakeDbDataSource.FakeDriver((_, _) => source);
        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["fake"] = driver },
            new FakeConnectionOptions("default"));
        await using var managerLifetime = manager.ConfigureAwait(true);

        var observed = new List<QueryExecuted>();
        using var bad = manager.Listen(_ => throw new InvalidOperationException("listener boom"));
        using var good = manager.Listen(observed.Add);

        var db = manager.Connection();
        Assert.Equal(7, await db.ScalarAsync<int>($"select {1}", Token).ConfigureAwait(true));
        Assert.Single(observed);

        source.FailureProvider = _ => new IOException("db boom");
        var error = await Assert.ThrowsAsync<IOException>(() => db.ScalarAsync<int>($"select {2}", Token)).ConfigureAwait(true);
        Assert.Equal("db boom", error.Message);
        Assert.Equal(2, observed.Count);
        Assert.False(observed[1].Succeeded);

        source.FailureProvider = null;
        var direct = new DatabaseConnection("direct", driver, source, observer: _ => throw new InvalidOperationException("observer boom"), ownsSources: false);
        await using var directLifetime = direct.ConfigureAwait(true);
        Assert.Equal(7, await direct.ScalarAsync<int>($"select {3}", Token).ConfigureAwait(true));
    }

    [Fact]
    public async Task StreamEvaluatesSourceLazilyAndCleansUpWhenReaderDisposeThrows()
    {
        using var writeSource = new FakeDbDataSource("write") { RowsProvider = _ => ["from-write"] };
        using var readSource = new FakeDbDataSource("read") { RowsProvider = _ => ["from-read"] };
        var driver = new FakeDbDataSource.FakeDriver((_, useReadReplica) => useReadReplica ? readSource : writeSource);
        var observed = new List<QueryExecuted>();
        var db = new DatabaseConnection("lazy", driver, writeSource, readSource, sticky: true, observer: observed.Add, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);

        // Create stream before writing; enumeration must resolve sticky WriteSource lazily.
        var lazyStream = db.StreamAsync($"select 1", static r => r.GetString(0), Token);
        await db.ExecuteAsync($"insert into t values ({1})", Token).ConfigureAwait(true);
        var items = new List<string>();
        await foreach (var item in lazyStream.ConfigureAwait(true))
            items.Add(item);
        Assert.Equal(["from-write"], items);
        Assert.Empty(readSource.ExecutedSql);

        // If reader.DisposeAsync() throws, command and connection must still be disposed and observer notified.
        var beforeNotifyCount = observed.Count;
        writeSource.ReaderProvider = _ => new ThrowingDisposeReader();
        var broken = db.StreamAsync($"select broken_dispose", static r => r.GetInt32(0), Token);
        await Assert.ThrowsAsync<IOException>(() => DrainAsync(broken)).ConfigureAwait(true);
        Assert.Equal(writeSource.CreatedConnections, writeSource.DisposedConnections);
        Assert.Equal(writeSource.CreatedCommands, writeSource.DisposedCommands);
        Assert.Equal(beforeNotifyCount + 1, observed.Count);
    }

    private static async Task DrainAsync<T>(IAsyncEnumerable<T> stream)
    {
        await foreach (var _ in stream.ConfigureAwait(false))
        {
        }
    }

    [Fact]
    public async Task QueryMultipleFallsBackSequentiallyWhenDriverCannotCreateBatch()
    {
        using var source = new FakeDbDataSource("seq", canCreateBatch: false)
        {
            RowsProvider = sql => sql.Contains("first", StringComparison.Ordinal) ? ["a", "b"] : ["only"],
        };
        var driver = new FakeDbDataSource.FakeDriver((_, _) => source);
        var db = new DatabaseConnection("seq", driver, source, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);

        var (firstRows, secondValue, empty) = await db.QueryMultipleAsync(
            [SqlQuery.Raw("select first"), SqlQuery.Raw("select second")],
            async (grid, ct) =>
            {
                var rows = await grid.ReadAsync(static r => r.GetString(0), ct).ConfigureAwait(true);
                var single = await grid.ReadSingleAsync(static r => r.GetString(0), ct).ConfigureAwait(true);
                var exhausted = await grid.ReadFirstOrDefaultAsync(static r => r.GetString(0), ct).ConfigureAwait(true);
                return (rows, single, exhausted);
            },
            Token).ConfigureAwait(true);

        Assert.Equal(["a", "b"], firstRows);
        Assert.Equal("only", secondValue);
        Assert.Null(empty);
        Assert.Equal(source.CreatedCommands, source.DisposedCommands);
        Assert.Equal(source.CreatedConnections, source.DisposedConnections);

        source.FailureProvider = sql => sql.Contains("boom", StringComparison.Ordinal) ? new IOException("seq boom") : null;
        await Assert.ThrowsAsync<IOException>(() => db.QueryMultipleAsync(
            [SqlQuery.Raw("select first"), SqlQuery.Raw("select boom")],
            async (grid, ct) =>
            {
                _ = await grid.ReadAsync(static r => r.GetString(0), ct).ConfigureAwait(true);
                return await grid.ReadAsync(static r => r.GetString(0), ct).ConfigureAwait(true);
            },
            Token)).ConfigureAwait(true);
        Assert.Equal(source.CreatedCommands, source.DisposedCommands);
    }

    [Fact]
    public async Task PostgresDriverUsesMultiHostDataSourceForCommaSeparatedHostsAndReadConnectionString()
    {
        var driver = new PostgresDatabaseDriver();

        var multiReadConnOpts = PostgresConnectionOptions.FromConnectionString(
            "multi-read-cs",
            "Host=primary.local;Database=app;Username=app;Password=secret",
            "Host=replica1.local,replica2.local;Database=app;Username=app;Password=secret");
        await using var multiRead = driver.CreateDataSource(multiReadConnOpts, useReadReplica: true);
        var multiReadSource = Assert.IsType<NpgsqlMultiHostDataSource>(multiRead);
        Assert.Equal("prefer-standby", new NpgsqlConnectionStringBuilder(multiReadSource.ConnectionString).TargetSessionAttributes);

        var multiWriteOpts = PostgresConnectionOptions.FromConnectionString(
            "multi-write-cs",
            "Host=primary1.local,primary2.local;Database=app;Username=app;Password=secret");
        await using var multiWrite = driver.CreateDataSource(multiWriteOpts, useReadReplica: false);
        var multiWriteSource = Assert.IsType<NpgsqlMultiHostDataSource>(multiWrite);
        Assert.NotEqual("prefer-standby", new NpgsqlConnectionStringBuilder(multiWriteSource.ConnectionString).TargetSessionAttributes);
    }

    private static async Task WriteInAsyncHelperAsync(IDatabaseConnection db)
    {
        await Task.Yield();
        await db.ExecuteAsync($"insert into t values ({99})", Token).ConfigureAwait(false);
    }

    private sealed class ThrowingDisposeReader : DbDataReader
    {
        private bool read;
        public override int FieldCount => 1;
        public override bool HasRows => true;
        public override bool IsClosed => false;
        public override int RecordsAffected => 0;
        public override int Depth => 0;
        public override object this[int ordinal] => 1;
        public override object this[string name] => 1;
        public override bool Read()
        {
            if (read)
                return false;
            read = true;
            return true;
        }
        public override bool NextResult() => false;
        public override bool IsDBNull(int ordinal) => false;
        public override bool GetBoolean(int ordinal) => true;
        public override byte GetByte(int ordinal) => 1;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => 'a';
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override string GetDataTypeName(int ordinal) => "int";
        public override DateTime GetDateTime(int ordinal) => DateTime.UnixEpoch;
        public override decimal GetDecimal(int ordinal) => 1m;
        public override double GetDouble(int ordinal) => 1d;
        public override Type GetFieldType(int ordinal) => typeof(int);
        public override float GetFloat(int ordinal) => 1f;
        public override Guid GetGuid(int ordinal) => Guid.Empty;
        public override short GetInt16(int ordinal) => 1;
        public override int GetInt32(int ordinal) => 1;
        public override long GetInt64(int ordinal) => 1L;
        public override string GetName(int ordinal) => "v";
        public override int GetOrdinal(string name) => 0;
        public override string GetString(int ordinal) => "1";
        public override object GetValue(int ordinal) => 1;
        public override int GetValues(object[] values) => 0;
        public override IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();
        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync().ConfigureAwait(false);
            throw new IOException("reader dispose boom");
        }
    }
}
