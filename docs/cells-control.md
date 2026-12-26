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

Repeat `TENANCY_SHARED_HOSTS` and `TENANCY_CENTRAL_HOSTS` of the application here, if it has them.
Then `tenant:create` refuses these hostnames, and `server:check` reports a tenant that has one.
Without them the tool does not know which hostnames the application reserves.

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

## Create a tenant

```sh
dotnet run -- tenant:create acme --cell=cell-a --name="Acme Inc" --hostname=acme.example.com --time-zone=Europe/Vienna
```

Without `--name` the tenant gets its code as its name, and without `--time-zone` it gets `UTC`.
Repeat `--hostname` for more hostnames, and write the one for links first.
The command checks everything before its first change.
The cell must be `active`, the code and the hostnames must be free, and the database login of the cell must exist.
Write a hostname without a port, because a tenant has it on every port.

Then the control tool does its part:

1. It adds the tenant with its cell and the status `provisioning`.
2. It creates a closed database with a new name, which the control login owns.
3. It takes all rights from `PUBLIC` and opens the database.
4. It marks the database for the tenant, and gives the cell login its rights on it.

The new database always has the encoding `UTF8`.
It is a copy of `template0`, so changes in `template1` do not reach it, and it gets the locale that the server got from `initdb`.
This locale must allow `UTF8`, as `C` and every locale with `UTF-8` in its name do.

Nobody serves the tenant yet.
The command prints what you must run in the cell, for example in one of its containers:

```text
Tenant 'acme' belongs to cell 'cell-a', but it is not served yet. Run this command in cell 'cell-a' to finish it:
  tenant:create acme --hostname=acme.example.com
Add --seed to run the tenant seeders too.
```

This command of the application runs the migrations with the login of the cell, and then makes the tenant `active`.
Before the control tool has finished its part, it fails, because the cell login cannot connect to the database.

The cell login may connect to the database and create schemas in it, but it does not own the database.
So it cannot open a database that a move closed.
This is only true for a login that is no superuser and has none of the attributes `createdb`, `createrole` and `replication`, also not through a group.
The groups `pg_execute_server_program` and `pg_write_server_files` make a login about as strong as a superuser, so it must not be in them either.
The command refuses every other cell login.

The control login must be able to act for it.
Run this once as an administrator for each cell login:

```sql
grant cell_a_tenants to control with admin false, inherit true, set true;
```

The same command changes nothing after it has finished, and prints the next command again.
With other options it refuses, because the tenant exists.

`operation:cancel {id}` takes the tenant from its cell, and deletes the database and the tenant.
It refuses when the cell has already finished the tenant, or when the database has data of somebody else.
When the server stops while it drops the database, the same command finishes the removal later.
A cancelled command can run again, and then it creates a database with another name.
A cell login that creates the table `framework.tenant_owner` itself, at the moment when a retry writes the mark, can block this operation.
Then the operation, its retry and its cancellation refuse, until an administrator looks into the database and removes the table.
A process that hung for a long time can leave an empty database behind that no tenant uses.

## Check the deployment

```sh
dotnet run -- server:check
```

The command compares the central database with itself and with each PostgreSQL server.
It only reads, and it needs no lock, so it can run at any time.
It prints one line for each problem:

- a tenant without a cell, in a retired cell, or not finished
- a tenant without a database, or with a closed one although no move is running
- a database with the wrong owner, wrong rights, objects of another login, or without the mark of its tenant
- a database whose removal somebody began
- a cell login that does not exist, is too powerful, or for which the control login may not act
- a schema of the central database, `postgres` or `template1` in which `PUBLIC` or a cell login may create objects
- one of these databases to which the control login may not connect
- a hostname that the application reserves
- a cell that does not know a key of another cell, or without a stored description
- an old copy that a move left behind
- queued and failed jobs in the queue of another cell, or in a queue that no cell reads
- a server that does not answer, or that has no setting `CONTROL_SERVER_<NAME>`

An unfinished tenant comes with the command that continues it.

It checks all servers at the same time, waits only a few seconds for each answer, and spends at most 2 minutes on each server.
So one lost server does not hide the problems of the others, and a locked table hides only the problems of its database.
The output says which checks are not complete.
A cell can replace everything inside its databases, for example a table by a view that calls a function.
So the tool never runs an object of a cell: it reads the catalog of PostgreSQL, and the mark only when it is an ordinary table.
It leaves out control characters in names.

A server that comes from PostgreSQL 14 or older still lets every login create objects in the schema `public`.
Such an object could run with the rights of the control login, so run the printed `revoke` command.
When a server does not let every login connect to `template1`, the output has the `grant connect` command for the control login.

It leaves out the rights and the content of a database while a move holds its tenant.
It finds jobs only in the `database` queue.

| Exit code | Meaning |
| --- | --- |
| `0` | There is no problem. |
| `1` | There are problems, or the central database did not answer. |
| `2` | A setting of the control tool is missing or wrong. |

The output contains no passwords and no keys.
When another command changes a tenant or a cell during the check, the output says so, and you run the check again.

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
