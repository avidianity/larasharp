# Database

`Larasharp.Database` is a reflection-free, Native-AOT-friendly raw SQL database layer built on `System.Data.Common` (`DbDataSource`, `DbConnection`, `DbTransaction`, `DbBatch`, `DbDataReader`).
PostgreSQL 19 (`Npgsql`) ships built-in under the `"pgsql"` driver.
Future drivers (SQLite, MySQL, SQL Server) implement `IDatabaseDriver` and `IDatabaseMigrationDialect` and register through `services.AddDatabaseDriver<TDriver>("name")`.

## Configuration

Set `DB_HOST`, `DB_PORT`, `DB_DATABASE`, `DB_USERNAME`, and `DB_PASSWORD` in `.env`.
Optional settings:

- `DB_CONNECTION` - Driver name (default `pgsql`).
- `DB_READ_HOSTS` - Comma-separated read replica hosts.
- `DB_STICKY` - Pin reads to the write connection after a write in the same scope (default `true`).
- `DB_SSLMODE` - PostgreSQL `SslMode` value (such as `Require`, `VerifyFull`, `Prefer`).
- `DB_TIMEOUT` - Command timeout in seconds.
- `DB_MAX_POOL_SIZE` - Maximum pool size.
- `DB_REQUIRE_HISTORY_TRIGGERS` - Enforce `history.capture()` triggers on public tables during `migrate` (default `true`).
  Tables without an `id` column can pass the primary key column name (or `pk=<column>`) to `history.capture()`, or rely on its row-fingerprint fallback for composite keys.

Run migrations as the schema owner and run the application under a least-privilege runtime role.
Grant the runtime role `INSERT` on `security_audit` and no write privileges on `history` or `migrations`.

## Queries, compile-time row mapping, and composition

Resolve `IDatabaseConnection` (default connection) or `IDatabaseManager` (named connections, destructive command guards, and query listeners).
Use interpolated `SqlQuery` strings so every interpolated value becomes a positional parameter (`$1, $2` on PostgreSQL, `@p0, @p1` on named-parameter drivers) and SQL injection is impossible by construction.

Annotate `partial` DTOs with `[SqlRow]` so `Larasharp.Database.Generators` emits a reflection-free `ISqlRow<T>` mapper and column metadata at compile time.
Property and parameter names map to `snake_case` columns by default, or use `[SqlColumn("name")]` to override a column name.

```csharp
[SqlRow]
public sealed partial record UserRow(Guid Id, string Email, [SqlColumn("bio_text")] string? Bio);

var where = SqlQuery.WhereAnd([
    SqlQuery.WhereIn(SqlQuery.Identifier("org_id"), orgIds),
    activeOnly ? SqlQuery.From($"active = {true}") : SqlQuery.Empty,
]);

var users = await db.QueryAsync<UserRow>(
    $"select id, email, bio_text from users where {where} order by id",
    cancellationToken);
```

For manual mapping without `[SqlRow]`, use `DbDataReaderExtensions`: `reader.Get<T>(ordinalOrName)`, `reader.GetNullable<T>(ordinalOrName)` for value types, and `reader.GetOrNull<T>(ordinalOrName)` for reference types.
For PostgreSQL `jsonb` parameters without explicit casts, pass `SqlQuery.Jsonb(json)`.

Import `Larasharp.Framework.Database` to pass interpolated strings directly, for example `await db.ExistsAsync($"select 1 from users where id = {id}", cancellationToken)`.

Available operations on `IDatabaseConnection`:

- `ExecuteAsync`, `ScalarAsync<T>`, `ExistsAsync`
- `QueryAsync<T>`, `QueryFirstAsync<T>`, `QueryFirstOrDefaultAsync<T>`, `QuerySingleAsync<T>`, `QuerySingleOrDefaultAsync<T>`
- `QueryMultipleAsync<T>` with `SqlGridReader` (`ReadAsync`, `ReadFirstOrDefaultAsync`, `ReadSingleAsync`, `ReadScalarAsync`) for multi-result-set queries in a single round-trip
- `StreamAsync<T>` (`IAsyncEnumerable<T>` for large result sets)
- `ExecuteBatchAsync` (uses `DbBatch` pipelining when supported by the driver)
- `ExecuteFileAsync`, `ScalarFileAsync<T>`, `QueryFileAsync<T>`, `QueryFileFirstOrDefaultAsync<T>`, `QueryFileSingleAsync<T>`, and `StreamFileAsync<T>` for cached named `.sql` files from `database/queries`
- `OnWrite()` to route read-returning statements such as `INSERT ... RETURNING` or `SELECT ... FOR UPDATE` to `WriteSource` and pin sticky reads
- `TransactionAsync` with `TransactionOptions(IsolationLevel, Attempts, RetryDelay, Time)` for automatic retries on transient failures (PostgreSQL `40P01` deadlock and `40001` serialization failure)
- `WithContextAsync(new DatabaseSessionContext(actor, requestId), ...)` for audit and history triggers, with or without a returned result
- `WithRawConnectionAsync` as a zero-overhead escape hatch that still joins ambient `DatabaseTransaction` scopes

Nested `TransactionAsync` and `WithContextAsync` calls on the same data source share one transaction via savepoints, isolate nested `AfterCommit` and `AfterRollback` callbacks, reject mismatched `IsolationLevel` or `Attempts` overrides, and restore the outer session context on return.

## Static SQL type safety with `SqlSchemaVerifier` and `sqlc`

In tests (`Larasharp.Testing`), call `SqlSchemaVerifier.VerifyAsync<TRow>(db, query)` or `SqlSchemaVerifier.VerifyFileAsync<TRow>(db, "query_name")` to run PostgreSQL `Parse` + `Describe` (`CommandBehavior.SchemaOnly`) against a migrated database without executing rows.
It checks column names and CLR types, and catches nullable database columns mapped to non-nullable C# properties.
`DateTimeOffset` matches `timestamptz` columns but not `timestamp` columns.

For strict build-time SQL-to-C# code generation against your migrations, pair `Larasharp.Database` with `sqlc` and `sqlc-gen-csharp` (`Npgsql` driver) through `WithRawConnectionAsync`:

```csharp
var invoice = await db.WithRawConnectionAsync(async (conn, tx, ct) =>
{
    var queries = new GeneratedQueries((NpgsqlConnection)conn, (NpgsqlTransaction?)tx);
    return await queries.GetInvoiceByIdAsync(invoiceId, ct);
}, useReadReplica: true, cancellationToken);
```

## Migrations and seeding

Call `MigrationRunner` directly or run CLI commands:

- `make:migration <name> [--down]` creates a UTC timestamped SQL file (with optional `-- +migrate Up` / `-- +migrate Down` skeleton).
- `migrate:status` lists applied batch numbers and pending files.
- `migrate [--pretend] [--no-history-check] [--force]` runs pending migrations under an advisory lock and checks SHA-256 drift.
- `migrate:rollback [--step=N] [--pretend] [--force]` rolls back the latest batch (or `N` migrations) using `-- +migrate Down`.
- `migrate:reset [--pretend] [--force]` rolls back all applied migrations.
- `migrate:refresh [--pretend] [--force] [--seed] [--class=SeederName]` resets, re-runs all migrations, and optionally seeds.
- `migrate:fresh [--pretend] [--force] [--seed] [--class=SeederName]` wipes schemas, re-runs all migrations, and optionally seeds.
- `db:wipe [--force]` drops application schemas.
- `db:seed [--class=SeederName] [--force]` runs a discovered `ISeeder` or `database/queries/seed.sql`.

Add `-- +migrate NoTransaction` to any migration file that executes non-transactional PostgreSQL DDL such as `CREATE INDEX CONCURRENTLY` or `ALTER TYPE ... ADD VALUE`.
Destructive commands require `local` or `testing` unless `--force` is passed.
Call `IDatabaseManager.ProhibitDestructiveCommands()` or pass `MigrationOptions(ProhibitDestructive: true)` to block `migrate:fresh`, `migrate:refresh`, `migrate:reset`, and `db:wipe` even when `--force` is supplied.
Never edit, reorder, or remove applied migration files.

The starter migrations include `-- +migrate Down` sections, so `migrate:reset` and `migrate:refresh` work on new applications.
Rolling back `20260101000000_history.sql` deletes all recorded history and security audit rows.
Applications scaffolded with 0.2.1 or earlier have starter migrations without `-- +migrate Down` sections.
On a disposable database, copy the new starter files and run `migrate:fresh`.
Everywhere else, keep the applied files unchanged.

Database commands print framework-authored reasons and SQL errors, for example `Migration '20260101000002_orders.sql' failed: 42P01: relation "customers" does not exist`.
Permission errors (`42501`) print the SQLSTATE without server message text, and non-PostgreSQL driver errors print only the failing migration file name.
Connection, authentication, and server failures print only a generic message, so infrastructure details stay out of the console.
Exceptions from application seeder code also print only a generic message, except for SQL errors.

## Observability and testing

Subscribe to `IDatabaseManager.Listen(Action<QueryExecuted>)` or `WhenQueryingForLongerThan(TimeSpan, Action<QueryExecuted>)`.
`QueryExecuted` carries SQL text, parameter count, duration, and failure info; parameter values are never logged.

In tests (`Larasharp.Testing`):

- `DatabaseQueryRecorder` records executed queries and provides `AssertQueryCount`, `AssertNoQueries`, `AssertNoFailures`, `AssertExecuted`, and `AssertNotExecuted`.
- `SqlSchemaVerifier.VerifyAsync<TRow>` and `SqlSchemaVerifier.VerifyFileAsync<TRow>` verify queries and `.sql` files against a migrated database schema without executing rows.

Set `TEST_DATABASE_URL` to a disposable PostgreSQL 19 maintenance database (`CREATEDB` privilege) to run integration tests.
Each test migrates an isolated template, clones it, and drops both databases afterward.
