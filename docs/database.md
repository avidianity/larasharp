# PostgreSQL 19

Use an Npgsql connection string for one application database.
Run migrations as the schema owner.
Use a separate runtime role with only the required table privileges.
Grant that role INSERT on security_audit and no write privileges on history or migrations.
Keep schema ownership, TRUNCATE and trigger management away from runtime roles.

## Commands

Call `MigrationCommand.RunAsync(args, connectionString, environment, directory, cancellationToken)` in the host.
Pass APP_ENV as environment and the database directory as directory.
When omitted, the runner reads published SQL from the executable directory.
The generator defaults to the working directory's database folder.

- `make:migration add_example` creates an empty UTC timestamped SQL file.
- `migrate:status` lists applied batch numbers and pending files.
- `migrate` runs all pending files and checks trigger coverage in one transaction under an advisory lock.
- `db:seed` executes the development seed script.
- `migrate:fresh` drops the public, framework and history schemas with CASCADE and runs all migrations again.

Only local and testing allow fresh and seed.
Use fresh only on a disposable application database.
A fresh migration also deletes queued jobs, failures, batches and database cache entries.
Keep transaction control out of migration files.
The runner computes SHA-256 over UTF-8 text with normalized line endings.
Never edit, reorder or remove applied files.
Add a new migration to correct earlier work.

## Queries and history

Place parameterized statements in database/queries and pass the filename without its extension.
Use trusted query names and pass input values through Dapper parameters.

```csharp
await SqlSession.RunAsync(source, actor, requestId, session =>
    session.ExecuteAsync("audit", new { @event = "access.denied", succeeded = false }),
    cancellationToken: token);
```

Use `session.QueryAsync<T>` for typed results.
Each callback shares one transaction and cancellation token.
Nested calls on the same data source share the transaction and use a savepoint.
A nested session restores the caller's actor and request ID when it returns.
If nested work throws, PostgreSQL rolls back to its savepoint.
Only that scope's rollback callbacks run, and the scope loses its commit callbacks.
Successful nested work keeps both sets of callbacks until the outer transaction finishes.
An uncaught exception rolls back the entire transaction.
Keep audit events fixed and free of user input.
The audit table accepts no payload.

Give each application table in public an id and an unconditional row trigger.

```sql
create trigger capture after insert or update or delete on example
for each row execute function history.capture('sensitive_column');
```

List every confidential column as a trigger argument, including columns containing nested secrets.
The trigger also excludes common secret and hash names.
Only migrations, security_audit and the dedicated history schema sit outside public table history.
History retains monthly UTC partitions indefinitely.
Restore by inserting the deleted row's before_row values and supplying any omitted required fields.
The insert produces its own history entry.

## Tests

Set TEST_DATABASE_URL to an Npgsql connection string for a disposable PostgreSQL 19 maintenance database.
The test account needs CREATEDB.
Each database test migrates an isolated template, clones it and removes both databases afterward.
Without TEST_DATABASE_URL the database integration tests skip.
