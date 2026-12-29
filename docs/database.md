# Database

`Larasharp.Database` is a reflection-free, Native-AOT-friendly raw SQL database layer built on `System.Data.Common` (`DbDataSource`, `DbConnection`, `DbTransaction`, `DbBatch`, `DbDataReader`).
The package holds the contracts and the shared logic only, and each database is a package of its own:

- `Larasharp.Database.Postgres` supports PostgreSQL 19 through `Npgsql` as the `"pgsql"` driver.
  With `DB_CONNECTION=pgsql`, it also registers `NpgsqlDataSource` for the central connection.
  With another database or none, an application can register its own `NpgsqlDataSource`.
- `Larasharp.Database.Sqlite` supports SQLite through `Microsoft.Data.Sqlite` as the `"sqlite"` driver.

The installer adds the package for the database you choose.
Install another driver package to use another database.
The [generated package list](architecture.md#installed-packages) registers each installed driver.
Other drivers implement `IDatabaseDriver` and `IDatabaseMigrationDialect`, and a provider registers them with `services.AddDatabaseDriver<TDriver>("name")`.
`make:migration` and `migrate` then work with the new driver, because they ask the driver and never compare its name.
[Tenancy](tenancy.md) works with every driver that implements `IDatabaseServer` and supplies its SQL files for `Larasharp.Tenancy`.
The driver reads its own settings in `ReadSettings`, where `SettingsError.Missing("ACME_FILE")` gives an error that the console shows.
A driver package can also register its own `ISettings<T>` record and override `IsConfigured` and `ReadCentralSettings` on `IDatabaseDriver`.
It also answers questions about its database, such as `ExistsAsync` for the validation rules `exists` and `unique`.
`ListTables`, `DefaultSchema`, `ReadAsText` and `ColumnProblem` serve only the checks of the testing package, so a first version can leave them out.
A driver that can open other databases beside the central one also implements `IDatabaseServer`.
Implement `DescribeFailure` too, so that a failed migration shows the reason.
Without it, the command reports `Runtime command failed. Check configuration, permissions and service availability. Check the application log if available.`
Its text must not contain file paths or connection details.
A driver can also implement `DescribeConnectionFailure`, so that a failed startup names the reason and the settings to check.

### SQL files of a package

A package embeds its SQL files once for each driver, and registers them as `PackageSql`.
Another package can add the files for its own driver in the same way, with the same package name:

```csharp
services.AddSingleton(new PackageSql("Acme.Shop", "acme", typeof(AcmeShopProvider).Assembly, "Acme.Shop.Sql"));
```

- `Acme.Shop.Sql.acme.<query>.sql` is the resource name of a query.
  It names its parameters, as in `@key`, and may leave out a parameter that its database does not need.
- `Acme.Shop.Sql.acme.migrations.<number>_<name>.sql` is the resource name of a migration, and `migrations:publish` writes it into the application.
  Choose a name that no other package uses, because the command finds a migration by its name.
  When it needs other commands than `migrate` afterwards, set `NextStep` to a sentence that names them.

A forgotten parameter fails on PostgreSQL with `42703: column "key" does not exist`, because PostgreSQL then reads `@key` as an operator and a column.
Create tables in a migration and not in a query, because `create table if not exists` can fail on PostgreSQL with `23505` when several processes start together.
On PostgreSQL, `migrate` reports `Missing history triggers` for a table in the schema `public` without one, so add the trigger in the migration or create the table in a schema of your package.

`PackageSqlFiles` runs the files of the driver that the connection has:

- `Central(package)` uses the database of the application, also while a tenant is active, and joins the transaction of the caller.
- `Separate(package, purpose)` uses its own connection and never joins a transaction, so its writes stay when the caller rolls back.
  SQLite has one writer at a time, so there the files run in a second database beside the first one, such as `app.cache.sqlite` for the purpose `cache`.
  `migrate` does not know that database, so the package creates its tables itself.
- `On(package, connection)` uses the connection that you pass, for example the one of a tenant.

The application does not start when a registered package has no files for its database, or fewer queries than for another driver.
Set `IsRequired = false` when the application has the package but selected something else.

## Configuration

`DatabaseOptions` owns the driver-independent settings (`DB_CONNECTION` and `DB_REQUIRE_HISTORY_TRIGGERS`), `PostgresSettings` (`Larasharp.Database.Postgres`) owns the PostgreSQL settings, and `SqliteSettings` (`Larasharp.Database.Sqlite`) owns the SQLite settings.
Change them in `config/DatabaseConfig.cs` through `SettingsStore.Change<T>`, or inject them from the container.
Set `DB_HOST`, `DB_PORT`, `DB_DATABASE`, `DB_USERNAME`, and `DB_PASSWORD` in `.env`.
Optional settings:

- `DB_CONNECTION` - Driver name (default `pgsql`).
- `DB_READ_HOSTS` - Comma-separated read replica hosts.
- `DB_STICKY` - Pin reads to the write connection after a write in the same scope (default `true`).
- `DB_SSLMODE` - PostgreSQL `SslMode` value (such as `Require`, `VerifyFull`, `Prefer`).
- `DB_TIMEOUT` - Command timeout in seconds.
- `DB_MAX_POOL_SIZE` - Maximum pool size.
- `DB_REQUIRE_HISTORY_TRIGGERS` - Enforce `history.capture()` triggers on public tables during `migrate` (default `true`).
  Attach a `history.capture()` trigger to every audited PostgreSQL table, even when your application creates it outside migrations.
  Tables without an `id` column can pass the primary key column name (or `pk=<column>`) to `history.capture()`, or rely on its row-fingerprint fallback for composite keys.

PostgreSQL uses a separate pool for each purpose passed to `PackageSqlFiles.Separate`, including the database cache.
Each pool opens connections on demand, up to four or the configured maximum, whichever is smaller.
Include those connections in the server budget for each application process.
Cache writes can finish even when transactions hold every application connection.
They survive a rollback and always use the primary server.

Run migrations as the schema owner and run the application under a least-privilege runtime role.
Grant the runtime role `INSERT` on `security_audit` and no write privileges on `history` or `migrations`.

### SQLite configuration

Set `DB_CONNECTION=sqlite` and `DB_DATABASE` in `.env` to a file path (relative paths resolve against the application root) or `:memory:`.
Host, port, username, and password are not required for SQLite.
Optional SQLite settings:

- `DB_FOREIGN_KEYS` - Enforce foreign key constraints per connection (default `true`).
- `DB_BUSY_TIMEOUT` - Lock wait timeout in milliseconds (`PRAGMA busy_timeout`, default unset).
  Setting `DB_BUSY_TIMEOUT` delegates lock waiting to SQLite's `busy_timeout` handler and sets `Microsoft.Data.Sqlite` `DefaultTimeout` to 1 second so lock retries do not double the wait, without interrupting ordinary long-running queries.
  When `DB_TIMEOUT` is also set and smaller than `DB_BUSY_TIMEOUT`, the effective `PRAGMA busy_timeout` is capped to `DB_TIMEOUT`.
  Except for the write lock of the cache file, values below 1000 ms still wait up to about 1 second under contention because `Microsoft.Data.Sqlite` enforces a 1-second minimum finite `CommandTimeout`.
- `DB_JOURNAL_MODE` - SQLite journal mode (`DELETE`, `TRUNCATE`, `PERSIST`, `MEMORY`, `WAL`, `OFF`; defaults to `WAL` for file databases, and skipped for `Mode=ReadOnly` connection strings).
- `DB_SYNCHRONOUS` - SQLite synchronization mode (`OFF`, `NORMAL`, `FULL`, `EXTRA`).
- `DB_TIMEOUT` - Default command timeout in seconds.
- `DB_SQLITE_DIR` - Folder for other SQLite databases such as tenants, relative to the application root (default `database/tenants`).

`DB_READ_HOSTS` and `DB_SSLMODE` do not apply to SQLite and are rejected at startup when configured with `DB_CONNECTION=sqlite`.
Opening a missing SQLite file at runtime throws a clear error instructing you to run `migrate`.
Connection strings that omit `Mode` also default to `Mode=ReadWrite` and require an existing file unless `Mode=ReadWriteCreate` is specified explicitly.
Running `migrate` or `migrate:fresh` creates the parent directory and SQLite file automatically.
Running `migrate --pretend` on a new application prints pending migrations without creating the SQLite file.
Each `:memory:` data source uses an isolated shared-cache in-memory database kept alive for the data source's lifetime so pooled connections share state without leaking across applications or tests.
Because `:memory:` uses SQLite shared-cache mode, a read on a separate connection while another connection holds an open write transaction waits until the command timeout and fails with SQLite error 6 (`SQLITE_LOCKED`).
Keep reads inside the active transaction on `:memory:`, or use a file database in WAL mode when testing concurrent readers and writers.

### Differences from PostgreSQL

- Session context: SQLite has no `set_config` or `current_setting`, so `WithContextAsync` tracks `DatabaseSessionContext` in memory per active transaction with full nested save and restore semantics (readable via `SqliteDatabaseDriver.GetSessionContext(tx)`).
- Timestamps: bound `DateTimeOffset`, `DateTimeKind.Utc`, and `DateTimeKind.Local` values normalize to UTC in fixed-width ISO-8601 format (`yyyy-MM-ddTHH:mm:ss.fffffffZ`), matching the `strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')` default so text ordering and equality match chronological order across offsets and precisions.
  `DateTimeKind.Unspecified` values bind as wall-clock text (`yyyy-MM-ddTHH:mm:ss.fffffff`) without a timezone suffix.
- Decimals: decimals bound into `TEXT` columns compare lexicographically as text, while decimals stored in `NUMERIC` or `REAL` columns are converted to IEEE 754 floating-point values and lose precision beyond 15 significant digits.
  A stored value with at most 15 significant digits is read back unchanged as `decimal`.
- Unsigned 64-bit integers: binding a `ulong` value above `long.MaxValue` throws `OverflowException` because SQLite stores signed 64-bit integers.
- Cancellation: `CancellationToken` is checked before executing SQLite commands, but `Microsoft.Data.Sqlite` does not interrupt an already-running query.
- Validation rules (`unique` and `exists`): on SQLite, `DatabaseRuleChecker` classifies the input once and compares per stored cell type using `typeof()`.
  String input against a `text` cell matches exact text only, with no numeric or boolean equivalence in `unique`, `exists`, `ignore`, or extra clauses (pass a `decimal`, not a `string`, when validating decimals stored in `TEXT` columns).
  String input against an `integer` or `real` cell compares numerically (exact 64-bit integer comparison for whole numbers in `Int64` range), and `"true"`/`"false"` match integer `1`/`0`.
  CLR numeric inputs (`int`, `long`, `decimal`, `double`, `float`, `Enum`) and CLR `bool` compare numerically against `integer`/`real` cells and also match the canonical text form stored in `text` cells (for example, `5m` matches `"5.0"` and `5` matches `"5.0"`).
  GUIDs (dashed `D`, braces `{...}` `B`, and undashed `N` against stored GUIDs without case-folding ordinary 32-character hex text), `DateOnly`, `TimeOnly`, and unambiguous ISO-8601 timestamps (with or without seconds, including `datetime-local` values like `2026-01-02T03:04` with optional `Z` or offset) match their canonical stored forms for string input.
  Offset-free timestamps are ambiguous: `unique` fails closed by matching both wall-clock and UTC stored readings, while `exists`, `ignore`, and extra clauses use the wall-clock (offset-free) reading only.
  Externally stored sub-millisecond timestamps with non-UTC offsets, non-ISO date/time text formats, scientific-notation decimals in `TEXT` columns, and case-insensitive text comparisons without `COLLATE NOCASE` are not matched automatically.
- Migrations: the `migrations` table has no PostgreSQL schema prefix, `VerifyAfterMigrateAsync` skips history-trigger checks, and migration locking uses a cross-process `.migrate.lock` file beside file databases (or an in-process gate for `:memory:`) acquired before opening any transaction.
  File locks on network drives (such as NFS or SMB) are unreliable, so run SQLite migrations against local disks only.
- Transient retries: `TransactionAsync` retries on `SQLITE_BUSY` (5) and `SQLITE_LOCKED` (6) instead of PostgreSQL `40P01` and `40001`.
- Batches: `Microsoft.Data.Sqlite` does not implement `DbBatch`, so `ExecuteBatchAsync` and multi-query `QueryMultipleAsync` fall back to sequential execution on the same connection and transaction.
- The database cache uses PostgreSQL or SQLite.
  SQLite keeps cache entries and locks in a separate file such as `app.cache.sqlite`, so cache writes survive application rollbacks.
  The first write creates the file and tables.
  Reads treat a missing file or table as an empty cache and report permission errors for inaccessible storage.
  Use `cache:clear` to clear entries while the application runs.
  Stop all processes that use the SQLite cache before deleting its database file together with its `-wal` and `-shm` files.
  Each process writes to the cache file one operation at a time.
  When another process holds the write lock, a write waits for it for at most `DB_BUSY_TIMEOUT`, or `DB_TIMEOUT` when that is not set, and `0` does not wait.
  That limit counts for the start and the end of the write separately.
  It does not count for the wait behind other writes of the same process, or for opening the file.
  Every write waits for the disk, so a slow or busy disk slows down rate limits and idempotency claims.
  `DB_SYNCHRONOUS=NORMAL` avoids most of that wait for the application database and the cache file, but a power failure can then lose the last writes.
- SQLite supports database queues, failed jobs, batches and locks on one machine.
  Run the jobs migration even for the synchronous queue because the lock store uses `job_atomics`.
  PostgreSQL HTTP stores still require PostgreSQL.
- Schema verification: `SqlSchemaVerifier` validates column names, SQLite storage affinities (`INTEGER`, `REAL`, `TEXT`, `BLOB`), and `NOT NULL` constraints on table columns, and throws `NotSupportedException` for computed expressions where SQLite `SchemaOnly` metadata reports no type or nullability.
- SQL translation: to translate PostgreSQL migrations and query files into SQLite files automatically for tests, install the optional `Larasharp.Database.Translation` package as described in [SQL translation](sql-translation.md).

### Rebuilding SQLite tables safely

SQLite ignores `PRAGMA foreign_keys` changes inside an active transaction, so dropping a parent table inside a default transactional migration silently deletes `ON DELETE CASCADE` child rows.
The SQLite migration dialect rejects any transactional migration that sets `PRAGMA foreign_keys` and instructs you to add `-- +migrate WithoutForeignKeys`.
To rebuild a table safely, add `-- +migrate WithoutForeignKeys` (valid for both `-- +migrate Up` and `-- +migrate Down`, and rejected on PostgreSQL or when combined with `-- +migrate NoTransaction`):

```sql
-- +migrate WithoutForeignKeys
-- +migrate Up
CREATE TABLE accounts_new (
    id INTEGER PRIMARY KEY,
    email TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL DEFAULT ''
);

INSERT INTO accounts_new (id, email)
SELECT id, email FROM accounts;

DROP TABLE accounts;
ALTER TABLE accounts_new RENAME TO accounts;
```

For `-- +migrate WithoutForeignKeys` migrations on SQLite, `MigrationRunner` disables `PRAGMA foreign_keys` before starting a transaction, runs the migration SQL and its history update in one transaction, executes `PRAGMA foreign_key_check` before committing, rolls everything back if any foreign-key violation is found (reporting the table names and violation counts), and always restores the connection settings afterward.
Nontransactional migrations (`-- +migrate NoTransaction`) also roll back any raw transaction left open on failure or completion, fail without recording the migration if a transaction was left open, and restore connection settings before returning the connection to the pool.
An unterminated `BEGIN` inside a SQLite `-- +migrate NoTransaction` migration is detected at run time rather than during preflight.
As a second defence, `SqliteDataSource` checks every connection opened from the pool, rolls back any open raw transaction first, and then reapplies the configured `PRAGMA foreign_keys` setting and resets `PRAGMA query_only = OFF`.

## Queries, compile-time row mapping, and composition

Resolve `IDatabaseConnection` (default connection) or `IDatabaseManager` (named connections, destructive command guards, and query listeners).
`IDatabaseManager.CentralConnection()` is the default connection of the application, also inside a [tenant](tenancy.md), where `Connection()` without a name is the connection of the tenant.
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

### Storing and querying `Ulid` values

`Ulid` binds as a 26-character lowercase text parameter and maps back from `text` columns in `[SqlRow]`, `ScalarAsync<Ulid>`, and `DbDataReaderExtensions` on PostgreSQL and SQLite.
Pass `Ulid[]`, `List<Ulid>`, or other `IEnumerable<Ulid>` values for PostgreSQL `text[]` parameters, and read array columns back as `Ulid[]` (or `Ulid?[]`).
Use `text collate "C"` rather than `char(26)` in PostgreSQL because comparing `char(26)` against a `text` parameter casts the column and defeats index lookups.
Specifying `collate "C"` preserves bytewise ASCII order so ULID time ordering holds under every database locale.
SQL text comparison is case-sensitive, so uppercase ULIDs already stored in a column must be converted with `lower()` before they are compared with `Ulid` parameters.

```sql
create table orders (
    id text collate "C" primary key,
    customer_id text collate "C" not null
);
```

```csharp
[SqlRow]
public sealed partial record OrderRow(Ulid Id, Ulid CustomerId);

[HttpGet("/orders/{id}")]
public async Task<IActionResult> Show(Ulid id, CancellationToken cancellationToken)
{
    var order = await db.QuerySingleOrDefaultAsync<OrderRow>(
        $"select id, customer_id from orders where id = {id}",
        cancellationToken);
    return order is null ? NotFound() : Ok(order);
}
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
- `ExecuteFileAsync`, `ScalarFileAsync<T>`, `QueryFileAsync<T>`, `QueryFileFirstOrDefaultAsync<T>`, `QueryFileSingleAsync<T>`, and `StreamFileAsync<T>` for cached named `.sql` files from `database/queries/<driver>`
- `OnWrite()` to route read-returning statements such as `INSERT ... RETURNING` or `SELECT ... FOR UPDATE` to `WriteSource` and pin sticky reads
- `TransactionAsync` with `TransactionOptions(IsolationLevel, Attempts, RetryDelay, Time)` for automatic retries on transient failures (PostgreSQL `40P01` deadlock and `40001` serialization failure)
- `WithContextAsync(new DatabaseSessionContext(actor, requestId), ...)` for audit and history triggers, with or without a returned result
- `WithRawConnectionAsync` as a zero-overhead escape hatch that still joins ambient `DatabaseTransaction` scopes

For background jobs that write audited rows, call `WithContextAsync` with a `DatabaseSessionContext` containing the actor and request ID.
Use the connection passed to the callback for those writes.

Nested `TransactionAsync` and `WithContextAsync` calls on the same data source share one transaction via savepoints, isolate nested `AfterCommit` and `AfterRollback` callbacks, reject mismatched `IsolationLevel` or `Attempts` overrides, and restore the outer session context on return.
`AfterRollback` also runs when the connection dies during the `COMMIT`, although the server may have committed the transaction.

## Static SQL type safety with `SqlSchemaVerifier` and `sqlc`

In tests (`Larasharp.Testing`), call `SqlSchemaVerifier.VerifyAsync<TRow>(db, query)` or `SqlSchemaVerifier.VerifyFileAsync<TRow>(db, "query_name")` to run PostgreSQL `Parse` + `Describe` (`CommandBehavior.SchemaOnly`) against a migrated database without executing rows.
It checks column names and CLR types, and catches nullable database columns mapped to non-nullable C# properties.
`DateTimeOffset` matches `timestamptz` columns but not `timestamp` columns.
A bound `DateTimeOffset` converts to UTC, because `timestamptz` stores an instant and not an offset.
A `SqlParameter` with the type `timetz` keeps its offset.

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

- `make:migration <name> [--down]` creates a UTC timestamped SQL file under `database/migrations/<driver>` (with optional `-- +migrate Up` / `-- +migrate Down` skeleton).
- `migrations:publish` writes the migrations of the installed packages that your application does not have yet.
  It writes only for the selected `DB_CONNECTION`, so run it once per supported database.
  It finds a migration by its name, so a second run writes nothing, and it never changes a file that exists.
  When it writes tenant migrations, run `tenant:install` and then `tenant:migrate`, because only `tenant:install` copies the history functions that they can need.
- `migrate:status` lists applied batch numbers and pending files.
- `migrate [--pretend] [--no-history-check] [--force]` runs pending migrations under an advisory lock and checks SHA-256 drift.
- `migrate:rollback [--step=N] [--pretend] [--force]` rolls back the latest batch (or `N` migrations) using `-- +migrate Down`.
- `migrate:reset [--pretend] [--force]` rolls back all applied migrations.
- `migrate:refresh [--pretend] [--force] [--seed] [--class=SeederName]` resets, re-runs all migrations, and optionally seeds.
- `migrate:fresh [--pretend] [--force] [--seed] [--class=SeederName]` wipes schemas, re-runs all migrations, and optionally seeds.
- `db:wipe [--force]` drops application schemas.
- `db:seed [--class=SeederName] [--force]` runs the `ISeeder` named `DatabaseSeeder`, or else `database/queries/<driver>/seed.sql`.
  `--class` runs another seeder, and the error for a missing seeder names the ones that exist.

Before any destructive work, `migrate:fresh` and `migrate:refresh` validate the migration layout, check driver directives (such as rejecting `-- +migrate WithoutForeignKeys` on PostgreSQL), and verify the requested seeder or `seed.sql` file.
When all migrations are transactional, `migrate:fresh` and `migrate:refresh` execute the wipe or rollback, the migrations, and any requested seed inside a single outer transaction, so a rejected statement rolls everything back without losing data.
If any migration uses `-- +migrate NoTransaction` or `-- +migrate WithoutForeignKeys`, the whole `migrate:fresh` or `migrate:refresh` run becomes non-atomic, and a later failure loses the old data.
Seeders run inside that transaction before migrations commit, so an `ISeeder` must use the `IDatabaseConnection` passed to `SeedAsync`; opening a separate connection blocks on locks until timeout on PostgreSQL and reads old data on SQLite.
A seeder reaches the cache, the queue and other services through `ServiceScope.Services`.
`db:seed` and the `migrate` commands do not start the application, so a seeder must not use a service that needs work done in `BootAsync` of its provider.
C# `ISeeder` implementations are not guarded against raw transaction commands on an unmanaged connection, and a raw `COMMIT` ends the outer transaction.
On PostgreSQL, a value added with `ALTER TYPE ... ADD VALUE` to an enum type outside the wiped schemas cannot be used by the seed in the same transactional run.
Transaction control inside transactional migrations and `seed.sql` is enforced by the database engine at execution time rather than by scanning SQL text:

- PostgreSQL executes each transactional migration and `seed.sql` inside a `DO ... BEGIN EXECUTE ... END` block, so PostgreSQL refuses `BEGIN`, `START TRANSACTION`, `COMMIT`, `ROLLBACK`, `ABORT`, `PREPARE TRANSACTION`, `SAVEPOINT`, `RELEASE SAVEPOINT`, `ROLLBACK TO SAVEPOINT`, and transaction control inside nested `DO` blocks.
  Savepoints inside transactional migrations are deliberately not supported on PostgreSQL; use `-- +migrate NoTransaction` when explicit transaction control is required.
  Before running the `DO` block, the runner saves the current PostgreSQL `statement_timeout`, sets `statement_timeout = 0` locally so a server-side per-statement timeout does not abort a multi-statement file (the Npgsql command timeout remains the limit), and restores the saved value afterward if the file left it at `0` (preserving any non-zero value the file set itself).
- SQLite installs a connection authorizer (`sqlite3_set_authorizer`) while each transactional migration, `-- +migrate WithoutForeignKeys` body, and `seed.sql` runs, refusing `BEGIN`, `COMMIT`, `END`, `ROLLBACK`, and `PRAGMA foreign_keys` assignments.
  Savepoints (`SAVEPOINT`, `RELEASE`, `ROLLBACK TO`) remain allowed on SQLite.

`migrate:fresh` refuses to run when `database/migrations/<driver>` is missing or contains no migration files; use `db:wipe` to empty a database on purpose.
Stray `.sql` files placed directly in `database/migrations` or `database/queries`, SQL files nested in subdirectories below the active driver folder, wrong-case driver folders, and wrong-case query filenames or extensions fail with an error before modifying the database.
When seeding without a registered `ISeeder`, a missing, empty, whitespace-only, or comment-only `seed.sql` file fails in `db:seed` and during preflight of `migrate:fresh --seed` and `migrate:refresh --seed`.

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
Permission errors (`42501`) print the SQLSTATE without server message text.
SQLite SQL errors (`SQLITE_ERROR`, `SQLITE_CONSTRAINT`, `SQLITE_MISMATCH`, `SQLITE_RANGE`) print the error code and sanitized message without file paths, while I/O, permission, and open failures print only a generic message.
Other non-PostgreSQL driver errors print only the failing migration file name.
Connection, authentication, and server failures print only a generic message, so infrastructure details stay out of the console.
Exceptions from application seeder code also print only a generic message, except for SQL errors.

## Observability and testing

Subscribe to `IDatabaseManager.Listen(Action<QueryExecuted>)` or `WhenQueryingForLongerThan(TimeSpan, Action<QueryExecuted>)`.
`QueryExecuted` carries SQL text, parameter count, duration, and failure info; parameter values are never logged.

In tests (`Larasharp.Testing`):

- `DatabaseQueryRecorder` records executed queries and provides `AssertQueryCount`, `AssertNoQueries`, `AssertNoFailures`, `AssertExecuted`, and `AssertNotExecuted`.
- `SqlSchemaVerifier.VerifyAsync<TRow>` and `SqlSchemaVerifier.VerifyFileAsync<TRow>` verify queries and `.sql` files against a migrated database schema without executing rows.

Set `TEST_DATABASE_URL` to a disposable PostgreSQL 19 maintenance database (`CREATEDB` privilege) to run integration tests.
The first test that needs the migrated tables prepares a template, each test works on its own copy and drops it, and the end of the run drops the template.

## Migration history queries

A driver can pass its `Larasharp.Framework.Database.PackageSql` to `Larasharp.Framework.Database.Migrations.MigrationSql`.
Use the assembly and resource prefix of the driver, for example `new PackageSql("Example.Database", "sample", typeof(SampleDriver).Assembly, "Example.Sql")`.
Embed these three resources using the driver's parameter syntax.

- `Example.Sql.sample.bootstrap.sql` creates the history table if absent and takes no parameters.
- `Example.Sql.sample.applied.sql` takes the row limit and returns rows ordered by migration name.
  Its columns in order are name (string), checksum (string) and batch (32-bit integer).
- `Example.Sql.sample.record.sql` inserts name, checksum and batch in that parameter order.

Use `Read` for an additional query without parameters or `Text` for its SQL text.
The dialect supplies any other queries it uses for locking, inspection or reset.
See [SQL resources](modules.md#sql-resources) for package migrations published into the application.
