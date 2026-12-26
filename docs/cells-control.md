# Cells: the control tool

`Larasharp.Tenancy.Cells.Control` is a command line tool for the operator of a deployment with [cells](cells.md).
It may create databases and logins, so give its settings only to the operator.
It runs in its own project, and an application must not reference it.

## Start

Create a console project, add the package, and call the tool from `Program.cs`:

```csharp
return await Larasharp.Framework.Tenancy.CellControl.RunAsync(args);
```

`dotnet run -- list` shows all commands, also without settings.

## Settings

The tool reads its own environment, and the file `.env` in its current folder.
The environment wins.
Give the file the mode `600`.

```dotenv
DB_CONNECTION=pgsql
DB_HOST=central.internal
DB_PORT=5432
DB_DATABASE=central
DB_USERNAME=control
DB_PASSWORD=
CONTROL_SERVER_EAST=postgresql://control:password@east.internal:5432
CONTROL_CELL_CELL_A_PASSWORD=
```

The settings `DB_*` name the central database.
Add one setting `CONTROL_SERVER_<NAME>` for each other PostgreSQL server that has tenant databases.
Its host and port must be equal to `database_server` of the cells on it.
Write special characters of a password as in a URL, for example `%40` for `@`.
Add one setting `CONTROL_CELL_<NAME>_PASSWORD` with the password for the database login of each cell.
Write the name of the cell in capital letters, with `_` for each `-`.
So cell `cell-a` needs `CONTROL_CELL_CELL_A_PASSWORD`.
The other settings of the connection, such as `DB_SSLMODE`, are the same for all servers.

The central database never contains a password.

The tool needs a direct connection to each PostgreSQL server, without a connection pooler such as PgBouncer.
Its lock belongs to one connection, and a pooler gives one connection to several processes.
So the tool refuses a pooler for the central database.
The application may still use one.

## Operations

Each command that changes the deployment writes an operation to `framework.operations` first.
Then it runs the operation, shows its ID and its steps, and waits for its end.
Only one process runs operations at a time, so a second command waits for the first one.

A command runs only its own operation, and never one that somebody else started.
The same command with the same input joins its unfinished operation instead of starting a second one.
After a failure or a cancellation it runs the same operation again.
It refuses while a cancellation of this operation is `broken`, because you gave the operation up.
After a finished operation it starts a new one.

- `operation:retry {id}` runs a failed operation again, or continues one that was interrupted.
  It keeps the ID, and steps that are already done change nothing.
- `operation:cancel {id}` gives an operation up.
  One that never started ends at once.
  One that was interrupted or failed is undone first.
  One that is already cancelled stays as it is, so newer work is safe.
  When another process runs the operation at this moment, that run ends first.
  Some operations have a point after which there is no way back.
  Then the command says so, and `operation:retry {id}` goes on.
  When somebody starts the operation again in the meantime, the command says so and runs nothing.
- `control:work` runs all waiting operations in the order of their creation, until it gets a stop signal.
  You need it only when something else than a command writes operations.
  When the central database does not answer, it says so once and tries again every second.
  It does the same behind an operation that needs your decision, and the waiting operations stay `pending`.

### When a command is interrupted

A command that you stop, for example with Ctrl+C, does not give its operation up.
It prints the ID, and you decide with `operation:retry {id}` or `operation:cancel {id}`.
After Ctrl+C in `operation:cancel {id}`, run the same command again.
A running `control:work` continues the operation by itself.

An operation whose process died stays `running`.
It can have left something half done, such as a closed tenant.
So every other command refuses to start and names this operation, until you continue it or cancel it.
A waiting operation that never started stops nobody.

A version of the control tool that does not know the action, or cannot read its input, changes nothing.
Use the version that started the operation.

The process also stops when it loses its connection to the central database, because it loses its lock with it.
It then prints how to continue.

### Errors

The column `status` says how an operation ended:

- `done`: it is complete.
- `failed`: it ended before its first change, or it made sure that nothing is left closed.
  Other operations can run.
- `cancelled`: you gave it up, and it is undone.
- `broken`: an error ended it after its first change, for example a server that did not answer.
  It can have left a tenant closed, so every other command refuses to start.
  Continue it with `operation:retry {id}`, or undo it with `operation:cancel {id}`.
  When the cancellation itself is broken, continue it with `operation:cancel {id}`.
  Then `operation:retry {id}` instead runs the operation forward to its end.

The error in the table never contains a password.
An unexpected failure stores only its type, and the process that ran it prints the details.

## Safe migrations

During a deploy, the old and the new version of the application use the same databases for a while.
Cells of older versions also share the central database with newer ones.
So before a deploy, the control tool reads the SQL of all pending migrations together, and refuses everything that is not on this list:

- `create schema`, `create table`, `create sequence`, `create type` and `create view` with a new name, and `comment on`.
  `if not exists` is accepted only for a schema.
  A type is an enum, a composite type or a range.
  Nothing may use the schema `history`, because the history trigger creates a table there each month.
- `alter table ... add column` with a built-in type or an enum, when the column allows null or has a harmless default.
  A harmless default is a plain value, or for a date or time also `now()`, `transaction_timestamp()`, `current_timestamp`, `current_date` and the like.
  A column that allows null and has no default may also have a type that an installed extension owns, for example `citext` or `vector`.
  `add column if not exists` and `alter table if exists` are refused, because they can do nothing without an error.
- `create index concurrently` that is not unique, on a table that exists.
- Changes of a new table, which are described next.

The tool reads from the catalog of each database which tables, column types, history triggers and extension types exist there.
It does not guess them from old migrations, so changes made by a person, a `do` block or C# code count too.
A table that neither the database nor a pending migration has is refused.
So is a name without a schema when a pending migration creates this name in another schema, or when pending migrations create it in two schemas.

These parts of an accepted statement are refused too:

- A default such as `gen_random_uuid()` or `clock_timestamp()` on a new column of an existing table, because PostgreSQL then rewrites the table.
  Allow null, and let the new version write the value.
- A column of the type `serial` or `bigserial` on an existing table.
- `create table ... as`.
  Copy rows in a job of the new version.
- A partition or child table of an existing table.
- `create extension`.
  Install the extension in every database by hand before the deploy.

The check stops with an error when the running version or another database has a migration that the new version does not have.
It accepts more migrations only at the end, because a lower version of the same line may return.
It also stops when the stored description of the running version has no migrations, because the check then does not know which tables that version uses.

The check also refuses the framework's own three migrations when they are pending.
`20260101000000_history.sql` creates a function and a trigger, and `20260101000001_jobs.sql` and `20261222000000_jobs_ready_index.sql` use `if not exists`.
So run the command `migrate` by hand first for a new database, and before an upgrade that brings a new migration of the framework.

### New tables

A table is new when a pending migration creates it, and neither the running version nor any database of the same kind has this migration.
The statements for it can be in the same file or in a later one.
Write the name of the table in the same way each time, always with or always without its schema.

A new table accepts indexes, `add column`, `add constraint`, `set not null`, `owner to`, `enable row level security`, `create policy`, `grant` and `insert`.
It also accepts the history trigger, which the migration runner needs by default on each table in the schema `public`:

```sql
create trigger capture after insert or update or delete on orders
for each row execute function history.capture();
```

The function may have arguments, but every other trigger is refused.

When a pending migration without a transaction inserts rows, the table must not have this trigger, because the runner sets the actor of the history only in a transaction.

A foreign key of a new table must never stop a delete or an update of the old version, which does not know the table.
So a key to an existing table has only one accepted form, with the name of the column:

```sql
create table orders (
    id int primary key,
    customer_id int not null references customers (id) on delete cascade
);
create index on orders (customer_id);
```

`on delete cascade` deletes the rows of the new table too.
If you do not want this, use a plain column without a foreign key, and add the key in a later deploy when no old version runs.
Seven more rules apply to such a key, and to each key to a new table whose rows the old version can delete through another key:

- It has `on delete cascade`.
- An index, a primary key or a unique constraint starts with its column.
  Without it, each delete by the old version reads the whole new table.
- The new table has a primary key that is not `deferrable`.
  Without it, PostgreSQL refuses to delete its rows as soon as a publication includes the table, and then the old version cannot delete its own row.
  A table that connects two others needs `primary key (order_id, product_id)`, because `unique (order_id, product_id)` is not enough.
- The key does not refer to a partition, because PostgreSQL then refuses an update that moves a row to another partition.
  Refer to the partitioned table itself.
- The column has exactly the type and collation of the column that it references, for example not `bigint` for an `int`.
  For a text, `collate "default"` is the same as no collation.
  With another type, PostgreSQL may not be able to use the index.
- The table keeps its owner.
- When the table has the history trigger, a migration also gives this trigger to the existing table.
  The trigger must be enabled in the database, for every row, and on each partition.
  The history needs an actor, and an old version that deletes from a table without a history may have none.

The runner puts all pending migrations in one transaction, unless one of them turns it off.
A lock on an existing table then stays until the last migration ends, so a migration must not run unknown code meanwhile.
PostgreSQL runs some expressions although the new table has no rows.
These are the defaults and checks that `alter table` adds, generated columns, indexes, partition keys and the limits of partitions.
The check accepts only these parts in them:

- Plain values, names of columns, `default`, `array[...]`, `and`, `or`, `not`, `is null`, `case`, `coalesce`, `nullif`, `greatest` and `least`.
- Casts to built-in types and enums.
- The usual operators, for example `=`, `<>`, `between`, `in ('a', 'b')`, `like`, `~`, `||`, `->>` and `@>`.
- `current_timestamp` and the like, and the usual built-in functions, for example `now`, `gen_random_uuid`, `uuidv7`, `nextval`, `lower`, `length`, `round`, `date_trunc`, `to_tsvector` and `jsonb_typeof`.
  Write `pg_catalog` in front of the function when the database has its own function with this name.

Everything else is refused, for example a function of your own or a query.
`create table` only stores its other defaults and checks, so they may use your own functions as long as no pending migration inserts rows.

An insert also runs all defaults, checks, types and policies of the new tables.
So these rules apply when any pending migration has an `insert`:

- The insert lists its rows with `values`, and has no query.
- The rules for expressions apply to the insert and to every part of the new tables.
- The new tables use only built-in types, enums and new types without a domain.
- `create table (like ...)` copies only a new table, and exclusion constraints are refused.

### Indexes on existing tables

Write `create index concurrently` alone in its migration, give it a name, and turn the transaction off:

```sql
-- +migrate NoTransaction
-- +migrate Up
create index concurrently orders_customer_id on orders (customer_id);
```

When such a build fails, PostgreSQL keeps an invalid index with this name.
Drop the invalid index first, and then run the migration again:

```sql
drop index concurrently orders_customer_id;
```

`if not exists` is refused, because it would accept the invalid index as complete.
If a released migration has it, do not change the file.
Check that no index with this name exists in the database, and run the command `migrate` of the new version by hand.

Each column needs a built-in type that PostgreSQL can always compare, an enum, or `citext`, `hstore` or `ltree` from an extension.
Arrays of these types are accepted for `btree` and `gin` indexes.
A `gist` index also accepts `point`, `box`, `polygon`, `circle`, `geometry` and `geography`, and an `hnsw` or `ivfflat` index accepts `vector` and `halfvec`.
Other types are refused, for example `json[]` or a composite type, because PostgreSQL builds the index and then fails when it compares two rows.

An expression or condition must not fail for a row, because the old version could not write this row.
Use columns, `coalesce` with one column, `nullif`, and operators that compare one column with plain values.
Do not mix a column of the type `date` with a `timestamp` in `coalesce`, because PostgreSQL cannot convert every date.
On a column of the type `text`, `varchar` or `char`, you may also use `lower`, `upper`, `trim`, `btrim`, `ltrim`, `rtrim`, `length`, `char_length` and `octet_length`, for example `lower(email)`.
Write `pg_catalog` in front of the function when the database has its own function with this name.
An operator or cast of your own is refused in an expression, and so is every index when the database has a default operator class of your own.
For a full-text search, `to_tsvector` is refused, because it fails for a long text.
Add a nullable column of the type `tsvector`, let the new version write it, and create the index on that column.
A cast such as `(data ->> 'age')::int`, a comparison of two columns, and a pattern from a column are refused.
`like` is accepted only on a text column, and its pattern must be a text literal without a cast, or with a cast to `text`.
A pattern must not end with the escape character, and a list of patterns needs the form `array['a%', 'b%']`.
The operators `->`, `->>`, `#>` and `#>>` are accepted only on a column of the type `jsonb`.
On `json` they fail for a value with `\u0000`, which `json` accepts and `jsonb` never stores.

### Split an unsafe change

Divide a change that takes something away into two releases.
For example, to rename the column `name` to `title`:

1. In the next version of the same line, add the new column.

   ```sql
   alter table products add column title text;
   ```

   This version writes both columns, and still reads `name`.
   When no process of the old version runs any more, a job copies `name` into `title` for the old rows in small steps.
2. When the job is done, use only `title` in the first version of the next version line, and drop the old column.

   ```sql
   alter table products drop column name;
   ```

   The check refuses this statement in a running cell.
   Create a cell of the new line, and move the tenants to it.
   A tenant is closed while its database is migrated during the move, so no old version uses it then.

Use the same two steps for a new type, `not null`, a unique index, a check or a removed table.
Cells of all lines share the central database, so keep the old form there.

### Older version lines

A version line gets no new migrations after a newer line has a cell.
The migrations of a database must be the first migrations of its version, in the same order, so a late migration would fit only one of the two lines.
Move the tenants of the older line to a cell of the newer line, and then deploy the change there.

Never change, rename or remove a migration that a database already applied.
When a migration is too old for its place, give the file a newer name only if no database applied it yet.

### What the check cannot see

Run the tests of the old version on the migrated database, because the check cannot find these problems:

- New rows or values that the old version does not understand.
- A new nullable column that the new version needs and the old version leaves empty.
- Seeders and C# code that change data at the start.
- How long a step takes on a large table.
- An index on long text: PostgreSQL refuses a value that is too long for the index, also when the old version writes it.
- `truncate` in the old version on a table to which a new foreign key refers.
- An old version that changes the `id` of a row to which a new foreign key refers.
- A prepared `select *` in the old version, which fails after `add column` with `cached plan must not change result type` until the connection is new.
- An `insert into archive select * from users` in the old version, which fails when `users` gets another column.
- A name without its table in a join of the old version, which becomes ambiguous when a second table gets a column with this name.
- A `search_path` that names `pg_catalog` after another schema.
  The check expects that PostgreSQL finds its own types, functions and operators first, as it does when the `search_path` does not name `pg_catalog`.
- A change of the database between the moment when the tool reads the catalog and the end of the migration.
- An event trigger, which can run its own code for each statement of a migration.
- A publication of single tables, or one with a column list or a row filter, that someone changes to include a new table.
- A cast or default operator class of your own that a default, check or index of a new table uses without naming it, when no pending migration inserts rows.
- A new schema or table that comes first in the `search_path` of the old version and hides a table with the same name.
