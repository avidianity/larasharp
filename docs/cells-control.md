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

Every connection of the tool looks for names only in the schema `pg_catalog`.
So a function that a cell puts into the schema `public` never runs with the rights of the control login.

## Cells

### Create a cell

First let the application of the new version describe itself, and copy the file to the control tool:

```bash
dotnet run -- cell:describe > cell.json
```

Then create the cell:

```bash
dotnet run -- cell:create cell-a --url=http://cell-a.internal:8080 --description=cell.json
```

- `--url` is the address of the web processes of the cell.
  It starts with `http` or `https`, and has no login, query, fragment or space.
- `--description` is the file from `cell:describe`.
  The version of the cell comes from it.
- `--server=east.internal:5432` names another PostgreSQL server for the tenant databases.
  It needs a setting `CONTROL_SERVER_<NAME>`.
  The central database stores the name in lower case.
- `--unnamed-stopped` confirms that no process without `APP_INSTANCE` runs.

The command checks everything before its first change.
The control login needs `createrole`, and must own the `framework` tables of the central database and the tenant databases, or be a member of their owner.
It needs no rights of a superuser.
Each server needs PostgreSQL 17 or later.

The first cell needs more care, because a process without `APP_INSTANCE` serves all tenants.
The command refuses while another login session is connected to the central database, and names these sessions.
It cannot tell whether such a session belongs to your application, for example when it is a monitoring tool.
Stop all processes without `APP_INSTANCE`, and then repeat the command with `--unnamed-stopped`.

After the checks, the command does these steps:

1. It adds the cell with the status `creating`.
2. It creates the PostgreSQL login on the central server, and on the server of the tenant databases when this is another one.
   The name has the name of the cell and a part of the ID of the operation, for example `cell_a_8b1d4f6a9c3e2b10`.
   PostgreSQL gets only a SCRAM verifier, which is a value to check the password with.
   So the password is never in SQL or in a log.
   It may have only ASCII characters.
3. It takes all rights of `PUBLIC` on the known tenant databases of these servers.
4. It gives the login the [rights on the framework tables](cells.md#database-rights).
5. It prints the name of the login, and waits up to 5 minutes for one `serve`, one `queue` and one `schedule` process with the new version.
6. It sets the address, the version and the status `active` in one transaction.

Start the processes of the cell while the command waits.
Use the printed login for `DB_USERNAME` and `TENANCY_DB_USERNAME`, and your password from `CONTROL_CELL_<NAME>_PASSWORD` for both.
The login has no rights on the central tables of your own application or on the `framework.oauth_` tables, so grant these yourself.
When the time is over, start the processes and repeat the same command.
It goes on with the same login.

A timeout of the first cell also stops all other operations, because no process without `APP_INSTANCE` can start any more.
Continue it, or give it up with `operation:cancel {id}`.
A cancellation removes the row and the login.
It refuses while a process of the cell runs, and there is no way back after the cell is `active`.
It also removes everything that the login created, in each database that it used.
The control login never takes over an object of a cell.
When a right or an object must stay because of another owner, the command names it with its database.
Remove it, and repeat the cancellation.
Such a failure ends as `failed`, so other operations can run.
It does not give `PUBLIC` the rights on the tenant databases back.

The command does not compare the keys and migrations of the new version with the other cells.
It also runs no migrations.
Run the central migrations before `cell:create`.

### List the cells

`cell:list` shows each cell with its status, version, address, server, login, tenants, unfinished moves, jobs and processes.
It changes nothing, and shows no password.
A process `without an answer` was killed, or cannot reach the central database.

`cell:list --json` prints the same as one JSON array for scripts.

### Remove a cell

1. `cell:drain cell-a` stops new tenants and moves into the cell.
   The cell still serves the tenants that it has.
   No command makes a cell `active` again after this one is complete.
2. Move its tenants to other cells.
3. Let its workers finish all jobs, and then stop its processes.
4. `cell:retire cell-a` blocks the login on each server and ends its sessions.

Requests without a tenant go to one `active` cell.
So `cell:drain` and `cell:retire` wait up to 30 seconds until each [router](cells.md) uses the change.
They name a router that answers but does not follow.
The status of the cell has changed then, and the same command waits again.

`cell:retire` refuses while the cell has tenants, unfinished moves, waiting or failed jobs, or a running process.
A process that was killed counts as running for 30 seconds.
After that the command ends its sessions and names it.
Make sure that this process does not run any more, because its old work could still write files or call other systems.

Before its first change, `cell:retire` checks that each server answers and that the control login may change the login of the cell.
A failure of `cell:drain` or `cell:retire` ends as `failed`, because the cell keeps its tenants or has none.
So it stops no other operation, and the same command finishes the work later.

When the server of the tenant databases is gone for good, use `cell:retire cell-a --server-gone`.
The command then needs only the central server.
It prints the statement that blocks the login on the lost server.
Run this statement first if the server ever comes back.
The command does not check that the server is really gone, so the login on a server that still runs stays open until you run this statement.
When the cell was only half created, its row goes away too, and nothing else reminds you of this login.

When a server fails in the middle of `cell:retire`, `cell:list` already shows the cell as `retired`, but its login on that server can still be open.
The failed operation names the server, so run the same command again when the server answers.

The row stays with the status `retired`, so the name cannot be used again.
The login stays too, because it can still own objects.

`cell:retire` also removes a cell that never became `active`, together with its row and its login.
You can use its name again.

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

## Copy a tenant database

A move to another cell copies the PostgreSQL database of the tenant.
On one server, PostgreSQL copies the files with `create database ... template`.
Between servers, the tool uses `pg_dump` and `pg_restore`.
The tool compares the system identifier of the servers, because two names can mean one server.

The steps run in this order: inspect, fence, copy, check, prepare, switch and keep.

- The fence takes the right to connect from the login of the old cell, and ends its sessions.
- The preparation lets the login of the new cell into the copy for `cell:prepare`, and closes the copy again.
  When the process is killed during the preparation, the copy stays open until the next preparation or the way back.
  The keep step accepts such a copy, so complete the preparation before the switch.
- After the switch, the keep step gives this login the rights on the database that the old login had.

The tenant is down from the fence until the end of the keep step, or until the way back.
Between the switch and the keep step, no cell can connect to the database.
From the switch, a move only goes forward: repeat the keep step until it succeeds, and never undo the move.

The tool reads each table of both databases once more to compare them, so the time grows with the size of the database.

After a move that went back, the comment of the database gets a line such as `larasharp move <id>: undone`.
The comment keeps one line for each such move.
A line stops a late process of its move, and it does not stop a new move.
Do not remove these lines.
Each attempt is a new move with a new ID, also when `operation:retry` starts a cancelled one again.

### Rights

The control login needs no superuser.
An administrator gives it these rights on each server:

```sql
create role control login createdb createrole password '...';
grant cell_east to control with admin true, inherit true, set true;
```

When the control login created the login of the cell itself, it has the admin right already, and it can give itself the other two.

- The control login must own the tenant databases.
- The login of the cell must own the objects in them.
- Each cell on one server needs its own login, and this login must not be a superuser.
- A role that has rights in the database must have the same name on the other server.
- Tables with `force row level security` also need `bypassrls` for the control login.

Between servers, `pg_restore` runs code of the tenant, for example in a check constraint or an index expression.
So it does not run with the control login.
The tool creates the login `larasharp_restore_<id>`, which can only become the login of the new cell, and deletes it after the restore.
For this, the control login of the target server needs `createrole`, and `pg_hba.conf` must let the temporary login in from the computer of the control tool.
The tool also deletes the objects that this login made in the copy.
When the restore fails or its process is killed, this login stays, and code of the tenant can have changed its password.
The next copy, way back or deletion of the copy stops the login, ends its sessions and deletes it.
A hostile tenant can use the login to leave an object in another database of the server.
PostgreSQL then refuses to delete the login, and the step fails until an administrator runs `drop owned by` for the login there.

**Warning:** A move runs code of the tenant with the rights of the login of the new cell.
This code can reach everything that this login can reach, also the databases of the other tenants in that cell.
Do not move a database out of a compromised cell before you have checked its functions, triggers, constraints and indexes.

A session of a superuser ignores the revoked right to connect.
The tool ends such sessions and closes the database, but do not work in it as a superuser during a move.

### Tools

A copy between servers needs `pg_dump` and `pg_restore` on the computer of the control tool.
Their major version must not be older than the source, and not newer than the target.

```dotenv
CONTROL_POSTGRES_TOOLS=/usr/lib/postgresql/19/bin
CONTROL_DUMP_FOLDER=/var/lib/larasharp/dumps
```

Without `CONTROL_POSTGRES_TOOLS`, the tool finds them in `PATH`.
Without `CONTROL_DUMP_FOLDER`, it writes the dump to the temporary folder of the system.
The folder must exist.
The tool makes a folder with the mode `700` in it, and removes that folder at the end and also after a failure.
When the process is killed, the dump stays until the next step of the same move removes it.
The tools get the password through their environment, and never as an argument.

### Disk space

- The server of the new cell needs the size of the database once more.
  PostgreSQL does not tell its free space, so check it before a move.
- Between servers, the dump folder needs up to the size of the database.
  The tool checks this before the first change.
- The old database stays until `tenant:drop-copy` removes it.

### What a copy refuses

The tool finds these things before it changes anything, and the message names each object:

- A server before PostgreSQL 17, and a standby server.
- A connection pooler such as PgBouncer in front of a server.
  Each `CONTROL_SERVER_<NAME>` must name the PostgreSQL server itself.
- Another program that would lose its place: a subscription, a publication, a replication slot or a prepared transaction.
- A foreign server or an event trigger.
- An object that does not belong to the login of the cell, or a right that its owner did not give.
- An object that its owner may not read itself.
- Changed rights on system objects or on the objects of an extension, and security labels.
- A right on the database that the login of the cell may give to others.
- A table `framework.revoked_tokens` that is not the one of the framework.
  The control login reads this table, and changed code in it would run with the rights of that login.
- Settings or default privileges of other logins, and settings that the control login may not write.
- A policy that names the login of the cell.
  Use `PUBLIC` instead.
- An index that is not valid, or a collation with another version than when it was made.

Between servers, it also refuses these:

- A server with a lower major version.
- A missing extension, one with another version, and one that only a superuser can install.
  Update or install it, but do not drop it only for the move, because that can delete columns with their values.
- A missing encoding, sort order or role, and a missing locale for `lc_collate` or `lc_ctype`.
- A table in its own tablespace, and foreign key checks that are switched off.
- A schema `public` that is missing or has another owner or comment.

Between servers, `pg_restore` calculates materialized views again.
Refresh them before the move, or the check fails when their rows are out of date.

The tool does not find a row whose text is larger than 1 GB before the fence, because it would need to read every row.
PostgreSQL cannot print such a row, and a `bytea` value counts twice its size.
The copy or its check then fails, and the tenant goes back to the old database without a loss.
