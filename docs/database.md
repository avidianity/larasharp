# Database

`Larasharp.Database` is a reflection-free, Native-AOT-friendly database layer built on `System.Data.Common` (`DbDataSource`, `DbConnection`, `DbTransaction`, `DbBatch`, `DbDataReader`).
PostgreSQL 19 (`Npgsql`) ships built-in under the `"pgsql"` driver.
Future drivers (SQLite, MySQL, SQL Server) implement `IDatabaseDriver` and `IDatabaseMigrationDialect` and register through `services.AddDatabaseDriver<TDriver>("name")`.

## Configuration

Set `DB_HOST`, `DB_PORT`, `DB_DATABASE`, `DB_USERNAME`, and `DB_PASSWORD` in `.env`.
Optional settings:

- `DB_CONNECTION` - Driver name (default `pgsql`).
- `DB_READ_HOSTS` - Comma-separated read replica hosts.
- `DB_STICKY` - Pin reads to the write connection after a write in the same async flow (default `true`).
- `DB_SSLMODE` - PostgreSQL `SslMode` value (such as `Require`, `VerifyFull`, `Prefer`).
- `DB_TIMEOUT` - Command timeout in seconds.
- `DB_MAX_POOL_SIZE` - Maximum pool size.
- `DB_REQUIRE_HISTORY_TRIGGERS` - Enforce `history.capture()` triggers on public tables during `migrate` (default `true`).

Run migrations as the schema owner and run the application under a least-privilege runtime role.
Grant the runtime role `INSERT` on `security_audit` and no write privileges on `history` or `migrations`.

## Queries, streaming, batching, and transactions

Resolve `IDatabaseConnection` (default connection) or `IDatabaseManager` (named connections and query listeners).
Use interpolated `SqlQuery` strings so every interpolated value becomes a positional parameter (`$1, $2` on PostgreSQL, `@p0, @p1` on named-parameter drivers) and SQL injection is impossible by construction.

```csharp
var table = SqlQuery.Identifier("users");
var filter = SqlQuery.From($"org_id = {orgId}");
if (activeOnly)
    filter = filter.Append($" and active = {true}");

var users = await db.QueryAsync(
    $"select id, email from {table} where {filter} order by id",
    static r => new UserRow(r.GetGuid(0), r.GetString(1)),
    cancellationToken);
```

Available operations on `IDatabaseConnection`:

- `ExecuteAsync`, `ScalarAsync<T>`, `QueryAsync<T>`, `QueryFirstOrDefaultAsync<T>`, `QuerySingleAsync<T>`
- `StreamAsync<T>` (`IAsyncEnumerable<T>` for large result sets)
- `ExecuteBatchAsync` (uses `DbBatch` pipelining when supported by the driver)
- `ExecuteFileAsync` and `QueryFileAsync<T>` (cached named `.sql` files from `database/queries` with embedded fallbacks)
- `TransactionAsync` with `TransactionOptions(IsolationLevel, Attempts, RetryDelay)` for automatic retries on transient failures (PostgreSQL `40P01` deadlock and `40001` serialization failure)
- `WithContextAsync(new DatabaseSessionContext(actor, requestId), ...)` for audit and history triggers
- `WithRawConnectionAsync` as a zero-overhead escape hatch that still joins ambient `DatabaseTransaction` scopes

Nested `TransactionAsync` and `WithContextAsync` calls on the same data source share one transaction via savepoints, isolate nested `AfterCommit` and `AfterRollback` callbacks, and restore the outer session context on return.

## Static SQL type safety with `sqlc`

For compile-time schema verification of raw `.sql` queries against your SQL migrations, pair `Larasharp.Database` with `sqlc` and `sqlc-gen-csharp` (`Npgsql` driver).
Run generated query classes through `WithRawConnectionAsync` so they participate in ambient transactions, `AfterCommit` hooks, and audit context:

```csharp
var invoice = await db.WithRawConnectionAsync(async (conn, tx, ct) =>
{
    var queries = new GeneratedQueries((NpgsqlConnection)conn, (NpgsqlTransaction?)tx);
    return await queries.GetInvoiceByIdAsync(invoiceId, ct);
}, useReadReplica: true, cancellationToken);
```

## Migrations and seeding

Call `MigrationRunner` directly or `MigrationCommand.RunAsync(args, connectionString, environment, directory, options, cancellationToken)`:

- `make:migration add_example [--down]` creates a UTC timestamped SQL file (with optional `-- +migrate Up` / `-- +migrate Down` skeleton).
- `migrate:status` lists applied batch numbers and pending files.
- `migrate [--pretend] [--no-history-check]` runs pending migrations under an advisory lock and checks SHA-256 drift.
- `migrate:rollback [--step=N] [--pretend]` rolls back the latest batch (or `N` migrations) using `-- +migrate Down`.
- `migrate:reset [--pretend] [--force]` rolls back all applied migrations.
- `migrate:refresh [--pretend] [--force]` resets and re-runs all migrations.
- `migrate:fresh [--force]` wipes schemas and re-runs all migrations.
- `db:wipe [--force]` drops application schemas.
- `db:seed [--class=SeederName] [--force]` runs a registered `ISeeder` or `database/queries/seed.sql`.

Add `-- +migrate NoTransaction` to any migration file that executes non-transactional PostgreSQL DDL such as `CREATE INDEX CONCURRENTLY` or `ALTER TYPE ... ADD VALUE`.
Destructive commands require `local` or `testing` unless `--force` is passed.
Never edit, reorder, or remove applied migration files.

## Observability and testing

Subscribe to `IDatabaseManager.Listen(Action<QueryExecuted>)` or `WhenQueryingForLongerThan(TimeSpan, Action<QueryExecuted>)`.
`QueryExecuted` carries SQL text, parameter count, duration, and failure info; parameter values are never logged.

In tests (`Larasharp.Testing`):

- `DatabaseQueryRecorder` records executed queries and provides `AssertQueryCount`, `AssertNoQueries`, `AssertNoFailures`, `AssertExecuted`, and `AssertNotExecuted`.
- `SqlSchemaVerifier.VerifyAsync(connection, query, expectedColumns)` runs `CommandBehavior.SchemaOnly` (`Parse` + `Describe`) against a migrated test database to verify column names and CLR types without executing rows.

Set `TEST_DATABASE_URL` to a disposable PostgreSQL 19 maintenance database (`CREATEDB` privilege) to run integration tests.
Each test migrates an isolated template, clones it, and drops both databases afterward.
