using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class DatabaseManagerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ManagesNamedConnectionsStickyReadWriteRoutingAndListeners()
    {
        using var writeSource = new FakeDbDataSource("write");
        using var readSource = new FakeDbDataSource("read");
        var driver = new FakeDbDataSource.FakeDriver((_, readOnly) => readOnly ? readSource : writeSource);
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IDatabaseDriver>("fake", driver);
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);

        var options = new FakeConnectionOptions("default", HasReader: true);
        var manager = new DatabaseManager(provider, options);
        await using var managerLifetime = manager.ConfigureAwait(true);

        using var analyticsSource = new FakeDbDataSource("analytics");
        manager.AddConnection(new FakeConnectionOptions("analytics"));
        Assert.Throws<InvalidOperationException>(() =>
            manager.AddConnection(new FakeConnectionOptions("analytics")));
        Assert.DoesNotContain("missing", Assert.Throws<KeyNotFoundException>(() => manager.Connection("missing")).Message, StringComparison.Ordinal);

        var observed = new List<QueryExecuted>();
        var slow = new List<QueryExecuted>();
        var neverSlow = new List<QueryExecuted>();
        using var listen = manager.Listen(observed.Add);
        using var slowListen = manager.WhenQueryingForLongerThan(TimeSpan.Zero, slow.Add);
        using var highThreshold = manager.WhenQueryingForLongerThan(TimeSpan.FromHours(1), neverSlow.Add);
        Assert.Throws<ArgumentOutOfRangeException>(() => manager.WhenQueryingForLongerThan(TimeSpan.FromMilliseconds(-1), _ => { }));

        var db = manager.Connection();
        Assert.Same(db, manager.Connection(""));
        Assert.Same(db, manager.Connection("default"));
        Assert.Same(writeSource, db.WriteSource);
        Assert.Same(readSource, db.ReadSource);

        readSource.ScalarProvider = _ => 11;
        writeSource.ScalarProvider = _ => 22;

        // Before any write, reads go to the read replica.
        Assert.Equal(11, await db.ScalarAsync<int>($"select {1}", Token).ConfigureAwait(true));
        Assert.Single(readSource.ExecutedSql);
        Assert.Empty(writeSource.ExecutedSql);

        // After a write, sticky=true pins subsequent reads in this async flow to WriteSource.
        Assert.Equal(1, await db.ExecuteAsync($"insert into t values ({5})", Token).ConfigureAwait(true));
        Assert.Equal(22, await db.ScalarAsync<int>($"select {2}", Token).ConfigureAwait(true));
        Assert.Equal(2, writeSource.ExecutedSql.Count);
        Assert.Single(readSource.ExecutedSql);

        Assert.Equal(3, observed.Count);
        Assert.Equal(3, slow.Count);
        Assert.Empty(neverSlow);
        listen.Dispose();
        slowListen.Dispose();
        highThreshold.Dispose();
        await db.ScalarAsync<int>($"select {3}", Token).ConfigureAwait(true);
        Assert.Equal(3, observed.Count);

        await manager.DisposeAsync().ConfigureAwait(true);
        await manager.DisposeAsync().ConfigureAwait(true);
        Assert.True(writeSource.Disposed);
        Assert.True(readSource.Disposed);
        Assert.False(analyticsSource.Disposed);
        Assert.Throws<ObjectDisposedException>(() => manager.Connection());
    }

    [Fact]
    public async Task NonStickyConnectionKeepsRoutingReadsToReplicaAndSupportsBatchingStreamingAndContext()
    {
        using var writeSource = new FakeDbDataSource("write", canCreateBatch: false)
        {
            RowsProvider = sql => sql.Contains("two", StringComparison.Ordinal) ? ["a", "b"]
                : sql.Contains("empty", StringComparison.Ordinal) ? []
                : ["only"],
            ScalarProvider = _ => DBNull.Value,
        };
        using var readSource = new FakeDbDataSource("read")
        {
            RowsProvider = _ => ["r1", "r2"],
            ScalarProvider = _ => 9,
        };
        var driver = new FakeDbDataSource.FakeDriver((_, readOnly) => readOnly ? readSource : writeSource);
        var observed = new List<QueryExecuted>();
        var db = new DatabaseConnection("nonsticky", driver, writeSource, readSource, sticky: false, observer: observed.Add, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);

        await db.ExecuteAsync($"insert into t values ({1})", Token).ConfigureAwait(true);
        Assert.Equal(9, await db.ScalarAsync<int>($"select {1}", Token).ConfigureAwait(true));
        Assert.Single(readSource.ExecutedSql);

        Assert.Equal(["r1", "r2"], await db.QueryAsync($"select 1", static r => r.GetString(0), Token).ConfigureAwait(true));
        Assert.Equal("r1", await db.QueryFirstOrDefaultAsync($"select 1", static r => r.GetString(0), Token).ConfigureAwait(true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.QuerySingleAsync($"select 1", static r => r.GetString(0), Token)).ConfigureAwait(true);

        var streamed = new List<string>();
        await foreach (var item in db.StreamAsync($"select 1", static r => r.GetString(0), Token).ConfigureAwait(true))
            streamed.Add(item);
        Assert.Equal(["r1", "r2"], streamed);

        // Empty batch and sequential fallback (canCreateBatch = false)
        Assert.Empty(await db.ExecuteBatchAsync([], Token).ConfigureAwait(true));
        var sequential = await db.ExecuteBatchAsync([SqlQuery.From($"insert {1}"), SqlQuery.From($"insert {2}")], Token).ConfigureAwait(true);
        Assert.Equal([1, 1], sequential);

        // Context nesting restores previous context and clears when outer had none
        var result = await db.WithContextAsync(new DatabaseSessionContext("outer", "r1"), async conn =>
        {
            Assert.Equal("only", await conn.QuerySingleAsync($"select single", static r => r.GetString(0), Token).ConfigureAwait(true));
            Assert.Null(await conn.QueryFirstOrDefaultAsync($"select empty", static r => r.GetString(0), Token).ConfigureAwait(true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => conn.QuerySingleAsync($"select empty", static r => r.GetString(0), Token)).ConfigureAwait(true);
            Assert.Equal(0, await conn.ScalarAsync<int>($"select null", Token).ConfigureAwait(true));
            await conn.WithContextAsync(new DatabaseSessionContext("inner", "r2"), _ => Task.FromResult(1), Token).ConfigureAwait(true);
            return "ok";
        }, Token).ConfigureAwait(true);
        Assert.Equal("ok", result);
        Assert.Equal(3, driver.ContextHistory.Count);
        Assert.Equal("outer", driver.ContextHistory[0]?.Actor);
        Assert.Equal("inner", driver.ContextHistory[1]?.Actor);
        Assert.Equal("outer", driver.ContextHistory[2]?.Actor);

        // Failure observation on command and stream
        readSource.FailureProvider = _ => new IOException("boom");
        await Assert.ThrowsAsync<IOException>(() => db.ScalarAsync<int>($"select fail", Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var _ in db.StreamAsync($"select fail", static r => r.GetString(0), Token).ConfigureAwait(true))
            {
            }
        }).ConfigureAwait(true);
        Assert.Contains(observed, entry => !entry.Succeeded && entry.Exception is IOException);

        // Empty SQL rejected
        await Assert.ThrowsAsync<ArgumentException>(() => db.ExecuteAsync(SqlQuery.Empty, Token)).ConfigureAwait(true);
        await db.DisposeAsync().ConfigureAwait(true);
        Assert.False(writeSource.Disposed);
    }

    [Fact]
    public async Task ExecutesBatchesFilesAndSessionsWithCachingAndMapFailureObservation()
    {
        var queryRoot = Directory.CreateTempSubdirectory("larasharp-dbmgr-");
        try
        {
            var fakeQueries = queryRoot.CreateSubdirectory(Path.Combine("queries", "fake"));
            await File.WriteAllTextAsync(Path.Combine(fakeQueries.FullName, "lock.sql"), "select 1;", Token).ConfigureAwait(true);
            await File.WriteAllTextAsync(Path.Combine(fakeQueries.FullName, "applied.sql"), "select 42;", Token).ConfigureAwait(true);
            using var source = new FakeDbDataSource("primary", canCreateBatch: true) { RowsProvider = _ => [42] };
            var driver = new FakeDbDataSource.FakeDriver((_, _) => source);
            var observed = new List<QueryExecuted>();
            var db = new DatabaseConnection("main", driver, source, directory: queryRoot.FullName, observer: observed.Add, ownsSources: false);
            await using var dbLifetime = db.ConfigureAwait(true);

            var batchResults = await db.ExecuteBatchAsync([SqlQuery.From($"insert {1}"), SqlQuery.From($"insert {2}")], Token).ConfigureAwait(true);
            Assert.Equal([1, 1], batchResults);
            Assert.Equal(1, await db.ExecuteFileAsync("lock", [("x", null)], Token).ConfigureAwait(true));
            var fileRows = await db.QueryFileAsync("applied", static r => r.GetInt32(0), cancellationToken: Token).ConfigureAwait(true);
            Assert.Equal([42], fileRows);

            // Stream and transaction non-generic overload inside an active transaction
            await db.TransactionAsync(async _ =>
            {
                var items = new List<int>();
                await foreach (var value in db.StreamAsync(SqlQuery.From($"select {42}"), static r => r.GetInt32(0), Token).ConfigureAwait(true))
                    items.Add(value);
                Assert.Equal([42], items);
            }, cancellationToken: Token).ConfigureAwait(true);

            var sessionResult = await SqlSession.RunAsync(source, driver, "bot", "req-1", async session =>
            {
                await session.ExecuteAsync(SqlQuery.From($"update t set x = {1}")).ConfigureAwait(true);
                var rows = await session.QueryAsync(SqlQuery.From($"select {42}"), static r => r.GetInt32(0)).ConfigureAwait(true);
                return rows[0];
            }, cancellationToken: Token).ConfigureAwait(true);
            Assert.Equal(42, sessionResult);

            source.FailureProvider = sql => sql.Contains("boom", StringComparison.Ordinal) ? new IOException("batch boom") : null;
            await Assert.ThrowsAsync<IOException>(() =>
                db.ExecuteBatchAsync([SqlQuery.Raw("boom")], Token)).ConfigureAwait(true);
            source.FailureProvider = null;

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in db.StreamAsync<int>(SqlQuery.From($"select {1}"), _ => throw new InvalidOperationException("map boom"), Token).ConfigureAwait(true))
                {
                }
            }).ConfigureAwait(true);
            Assert.Contains(observed, entry => !entry.Succeeded && entry.Exception is InvalidOperationException);

            // Unobserved connection with ownsSources=true disposes cleanly (single source)
            using var ownedSingle = new FakeDbDataSource("single");
            var ownedDb = new DatabaseConnection("single", driver, ownedSingle, ownsSources: true);
            await ownedDb.DisposeAsync().ConfigureAwait(true);
            await ownedDb.DisposeAsync().ConfigureAwait(true);
            Assert.True(ownedSingle.Disposed);
        }
        finally
        {
            queryRoot.Delete(recursive: true);
        }

        var temp = Directory.CreateTempSubdirectory("larasharp-cache-");
        try
        {
            var driverDir = temp.CreateSubdirectory("pgsql");
            var path = Path.Combine(driverDir.FullName, "sample.sql");
            await File.WriteAllTextAsync(path, "select 1;", Token).ConfigureAwait(true);
            Assert.Equal("select 1;", SqlFileCatalog.Read(temp.FullName, "pgsql", "sample"));
            Assert.Equal("select 1;", SqlFileCatalog.Read(temp.FullName, "pgsql", "sample"));
            await File.WriteAllTextAsync(path, "select 22;", Token).ConfigureAwait(true);
            Assert.Equal("select 22;", SqlFileCatalog.Read(temp.FullName, "pgsql", "sample"));
            Assert.Throws<FileNotFoundException>(() => SqlFileCatalog.Read(temp.FullName, "sqlite", "sample"));
            Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(temp.FullName, "../pgsql", "sample"));
            Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(temp.FullName, "..", "sample"));
            Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(temp.FullName, "pgsql", "../sample"));
            Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(temp.FullName, "pgsql", "sub/sample"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RejectsMissingDriverAndSupportsPostgresConfigurationAndTransientClassification()
    {
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal);
        var manager = new DatabaseManager(drivers, new FakeConnectionOptions("default", Driver: "missing"));
        await using var managerLifetime = manager.ConfigureAwait(true);
        Assert.Throws<InvalidOperationException>(() => manager.Connection());

        var emptyServices = new ServiceCollection().BuildServiceProvider();
        await using var emptyLifetime = emptyServices.ConfigureAwait(true);
        var diManager = new DatabaseManager(emptyServices, new FakeConnectionOptions("default", Driver: "missing"));
        await using var diManagerLifetime = diManager.ConfigureAwait(true);
        Assert.DoesNotContain("missing", Assert.Throws<InvalidOperationException>(() => diManager.Connection()).Message, StringComparison.Ordinal);

        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, """

            DB_CONNECTION=pgsql
            DB_HOST=primary.local
            DB_READ_HOSTS=replica1.local,replica2.local
            DB_PORT=5432
            DB_DATABASE=app
            DB_USERNAME=app
            DB_PASSWORD=secret-pass
            DB_STICKY=false
            DB_SSLMODE=Prefer
            DB_TIMEOUT=15
            DB_MAX_POOL_SIZE=30
            """, Token).ConfigureAwait(true);
        var appOptions = SettingsStore.Load(fixture.PathName);
        var dbOptions = appOptions.Get<DatabaseOptions>();
        var pgSettings = appOptions.Get<PostgresSettings>();
        Assert.Equal("pgsql", dbOptions.Driver);
        Assert.Equal(["replica1.local", "replica2.local"], pgSettings.ReadHosts);
        Assert.False(pgSettings.Sticky);
        Assert.Equal("Prefer", pgSettings.SslMode);
        Assert.Equal(15, pgSettings.CommandTimeoutSeconds);
        Assert.Equal(30, pgSettings.MaxPoolSize);

        var connString = pgSettings.ToConnectionOptions().BuildConnectionString(readOnly: false);
        var parsed = new NpgsqlConnectionStringBuilder(connString);
        Assert.Equal("primary.local", parsed.Host);
        Assert.Equal(SslMode.Prefer, parsed.SslMode);
        Assert.Equal(15, parsed.CommandTimeout);
        Assert.Equal(30, parsed.MaxPoolSize);

        var driver = new PostgresDatabaseDriver();
        Assert.Equal("pgsql", driver.Name);
        var connOpts = pgSettings.ToConnectionOptions();
        await using var multiRead = driver.CreateDataSource(connOpts, useReadReplica: true);
        Assert.IsAssignableFrom<NpgsqlDataSource>(multiRead);
        var singleReadOpts = PostgresConnectionOptions.FromConnectionString("s", connString, connString);
        await using var singleRead = driver.CreateDataSource(singleReadOpts, useReadReplica: true);
        Assert.IsAssignableFrom<NpgsqlDataSource>(singleRead);

        var invalidSsl = connOpts with { SslMode = "NotARealMode" };
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(invalidSsl));

        var deadlock = new PostgresException("deadlock", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);
        var serialization = new PostgresException("serial", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
        var unique = new PostgresException("unique", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation);
        Assert.True(driver.IsTransientFailure(deadlock));
        Assert.True(driver.IsTransientFailure(new InvalidOperationException("wrapped", serialization)));
        Assert.False(driver.IsTransientFailure(unique));
        Assert.False(driver.IsTransientFailure(new InvalidOperationException("other")));

        var services = new ServiceCollection();
        new ConfigurationServiceProvider(appOptions).Register(services);
        services.AddDatabaseDriver<PostgresDatabaseDriver>("custom-pgsql");
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);
        Assert.IsType<PostgresDatabaseDriver>(provider.GetRequiredKeyedService<IDatabaseDriver>("custom-pgsql"));
        Assert.NotNull(provider.GetRequiredService<IDatabaseManager>());
        Assert.Same(provider.GetRequiredService<IDatabaseManager>(), new Larasharp.Framework.Bootstrap.ApplicationServices(provider).Database);
        Assert.NotNull(provider.GetRequiredService<NpgsqlDataSource>());

        using var customFixture = new Fixture();
        await File.AppendAllTextAsync(customFixture.PathName, """

            DB_CONNECTION=sqlite
            DB_HOST=local
            DB_PORT=5432
            DB_DATABASE=app
            DB_USERNAME=app
            DB_PASSWORD=secret-pass
            """, Token).ConfigureAwait(true);
        var customServices = new ServiceCollection();
        new ConfigurationServiceProvider(SettingsStore.Load(customFixture.PathName)).Register(customServices);
        new DatabaseServiceProvider().Register(customServices);
        new PostgresDatabaseServiceProvider().Register(customServices);
        new SqliteDatabaseServiceProvider().Register(customServices);
        var customProvider = customServices.BuildServiceProvider();
        await using var customLifetime = customProvider.ConfigureAwait(true);
        Assert.Null(customProvider.GetService<NpgsqlDataSource>());
    }

    [Fact]
    public async Task DisposesConnectionAndCommandWhenStreamOpenFailsAndPreservesStickyWritesAcrossBatchAndRaw()
    {
        using var writeSource = new FakeDbDataSource("write") { ScalarProvider = _ => 22 };
        using var readSource = new FakeDbDataSource("read")
        {
            ScalarProvider = _ => 11,
            FailureProvider = sql => sql.Contains("fail_stream", StringComparison.Ordinal) ? new IOException("stream boom") : null,
        };
        var driver = new FakeDbDataSource.FakeDriver((_, useReadReplica) => useReadReplica ? readSource : writeSource);

        var streamDb = new DatabaseConnection("stream", driver, writeSource, readSource, sticky: true, ownsSources: false);
        await using var streamDbLifetime = streamDb.ConfigureAwait(true);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var _ in streamDb.StreamAsync($"select fail_stream", static r => r.GetInt32(0), Token).ConfigureAwait(true))
            {
            }
        }).ConfigureAwait(true);
        Assert.Equal(readSource.CreatedConnections, readSource.DisposedConnections);
        Assert.Equal(readSource.CreatedCommands, readSource.DisposedCommands);

        var batchDb = new DatabaseConnection("batch", driver, writeSource, readSource, sticky: true, ownsSources: false);
        await using var batchDbLifetime = batchDb.ConfigureAwait(true);
        Assert.Equal(11, await batchDb.ScalarAsync<int>($"select before_batch", Token).ConfigureAwait(true));
        await batchDb.ExecuteBatchAsync([SqlQuery.From($"insert into t values ({1})")], Token).ConfigureAwait(true);
        Assert.Equal(22, await batchDb.ScalarAsync<int>($"select after_batch", Token).ConfigureAwait(true));

        var rawDb = new DatabaseConnection("raw", driver, writeSource, readSource, sticky: true, ownsSources: false);
        await using var rawDbLifetime = rawDb.ConfigureAwait(true);
        Assert.Equal(11, await rawDb.ScalarAsync<int>($"select before_raw", Token).ConfigureAwait(true));
        await rawDb.WithRawConnectionAsync((_, _, _) => Task.FromResult(1), useReadReplica: false, Token).ConfigureAwait(true);
        Assert.Equal(22, await rawDb.ScalarAsync<int>($"select after_raw", Token).ConfigureAwait(true));
    }

    [Fact]
    public async Task DisposesWriteSourceOnReplicaBuildFailureDoesNotCacheBuildErrorsAndIsolatesDisposalErrors()
    {
        FakeDbDataSource? firstWrite = null;
        using var secondWrite = new FakeDbDataSource("write-2");
        using var secondRead = new FakeDbDataSource("read-2");
        var attempt = 0;
        var driver = new FakeDbDataSource.FakeDriver((_, useReadReplica) =>
        {
            if (!useReadReplica)
            {
                attempt++;
                if (attempt == 1)
                {
                    firstWrite = new FakeDbDataSource("write-1");
                    return firstWrite;
                }
                return secondWrite;
            }
            if (attempt == 1)
                throw new InvalidOperationException("replica unavailable");
            return secondRead;
        });

        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["fake"] = driver },
            new FakeConnectionOptions("default", HasReader: true));
        await using var managerLifetime = manager.ConfigureAwait(true);

        Assert.Throws<InvalidOperationException>(() => manager.Connection());
        Assert.NotNull(firstWrite);
        Assert.True(firstWrite.Disposed);

        var recovered = manager.Connection();
        Assert.Same(secondWrite, recovered.WriteSource);
        Assert.Same(secondRead, recovered.ReadSource);

        secondWrite.DisposeFailure = () => new IOException("write dispose failed");
        secondRead.DisposeFailure = () => new InvalidOperationException("read dispose failed");
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => manager.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.True(secondWrite.Disposed);
        Assert.True(secondRead.Disposed);

        using var singleFail = new FakeDbDataSource("single-fail") { DisposeFailure = () => new IOException("single dispose failed") };
        var singleDb = new DatabaseConnection("single-fail", driver, singleFail, ownsSources: true);
        await using (singleDb.ConfigureAwait(true))
            await Assert.ThrowsAsync<IOException>(() => singleDb.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.True(singleFail.Disposed);
    }
}
