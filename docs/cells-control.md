# Cells: the control tool

`Larasharp.Tenancy.Cells.Control` is a command line tool for the operator of a deployment with [cells](cells.md).
It may create databases and logins, so give its settings only to the operator.
It runs in its own project, and an application must not reference it.

## Start

If you have never used cells, start with the guide [from one application to two cells](cells-guide.md).

Create a console project next to your application, and add the package:

```sh
dotnet new console --name Control
dotnet add Control package Larasharp.Tenancy.Cells.Control
```

Replace `Control/Program.cs` with this program:

```csharp
return await Larasharp.Framework.Tenancy.CellControl.RunAsync(args);
```

`dotnet run -- list` shows all commands, also without settings.

This guide uses commands of two programs:

- `dotnet run -- ...` is the control tool, in the folder `Control`.
- `dotnet run --project app -- ...` is your application, in its own folder.
  In a release, run its program there instead, for example `dotnet MyApp.Host.dll cell:describe`.
  The current folder must be the one that contains `database`.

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
dotnet run --project app -- cell:describe > cell.json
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
The command also refuses the first cell while tenants without a cell exist, and says how many there are.
No command brings them into a cell, so nobody could serve them any more.
Closed tenants do not count.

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

The command refuses the address of another cell, and keys that do not [fit the other cells](#change-a-key).
It does not compare the migrations of the new version with the other cells.
The command also runs no migrations.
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
   A cell that drains takes no tenant, so [these moves cannot go back](#bring-a-tenant-back).
   When you want to keep the way back for a while, move the tenants first, and drain the cell later.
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
Run this once as an administrator for each cell login, with the name that `cell:create` printed:

```sql
grant cell_a_tenants to control with admin true, inherit true, set true;
```

`tenant:create` works without the admin right, but [a move](#move-a-tenant) needs it.

A router knows the tenant about one second after it became `active`, and answers 404 before.

The same command changes nothing after it has finished, and prints the next command again.
With other options it refuses, because the tenant exists.

`operation:cancel {id}` takes the tenant from its cell, and deletes the database and the tenant.
It refuses when the cell has already finished the tenant, or when the database has data of somebody else.
When the server stops while it drops the database, the same command finishes the removal later.
A cancelled command can run again, and then it creates a database with another name.
A cell login that creates the table `framework.tenant_owner` itself, at the moment when a retry writes the mark, can block this operation.
Then the operation, its retry and its cancellation refuse, until an administrator looks into the database and removes the table.
A process that hung for a long time can leave an empty database behind that no tenant uses.

## Move a tenant

```sh
dotnet run -- tenant:move acme --to=cell-b
```

The command brings a tenant with a copy of its database to another cell, also on another PostgreSQL server.
The tenant is closed from the close until the last step, and its size decides how long this takes.
Read [what a copy needs and refuses](#copy-a-tenant-database) first.
Unlike `tenant:create`, a move needs the admin right on the logins of both cells, also on one server:

```sql
grant cell_a_tenants, cell_b_tenants to control with admin true, inherit true, set true;
```

The command checks everything before its first change:

- The new cell is `active`, and its version line is not lower.
- The new cell knows each waiting or failed job of the tenant in the `database` queue.
- The [keys](#keys-in-a-move) of both cells fit together.
- The migrations that ran for the tenant are the first tenant migrations of the new version, in the same order and with the same text.
  So a new migration must sort after all older ones.
- Both cells have a `serve`, a `queue` and a `schedule` process that answers.
- Their database logins are safe, and the control login may act for them.
- The copy of the database is possible.
  The command prints the size, because PostgreSQL does not tell its free space.

It does not check the jobs in the callbacks of a job batch.

Then it does these steps:

1. It closes the tenant, and waits until the old cell has no work for it.
   `--drain-limit=60` is the time in seconds for processes that answer.
   A process that does not answer counts as ended after 5 minutes.
   This is also true for a process that was killed shortly before the move, so the tenant can stay closed for these minutes.
   `cell:list` shows such a process as `without an answer`, so look there first.
2. It closes the old database, copies it, and compares both databases.
3. It waits until the copy has the migrations of the new version.
   When some are missing, it prints a command that you run in the new cell, for example in one of its containers:

   ```text
   Run this command in cell 'cell-b' now. The move goes on when all its migrations ran:
     cell:prepare 01a2b37a-d99b-7e67-aab4-33c9f8857d7d
   ```

   `--prepare-limit=15` is the time in minutes for this step.
   When it passes, the move goes back and says how many migrations did not run.
   The next move prints the command with another ID.
   `cell:prepare` refuses while the copy is not ready yet.
   When it says that the database is ready but the move still waits, it ran in an older image than the one of the new cell.
4. It gives the tenant and its jobs to the new cell in one transaction.
   This is the switch.
5. It opens the new database, and waits until the new cell and the routers know the change.
   After 30 seconds it opens the tenant anyway, and names each process that is late.
   Such a process refuses the tenant until it knows the change.
   A router that was killed cannot remove its row from the central database.
   So the move waits until this router has not answered for 30 seconds, and the tenant can stay closed for up to 30 seconds longer.
   A router that stops with `SIGTERM` removes its row and costs no time.
   A process of the new cell that stops answering at this moment can make this wait up to 5 minutes long.

A cell can switch to another version between two moves.
So each run reads the version, the address, the keys, the jobs and the migrations of both cells again.

### Keys in a move

Both cells must know the key with which the other one writes, as [between all cells](#change-a-key).
The new cell must also know every previous key of the old cell, or the move stops.

`cell:check` only warns about a missing previous key, but a move is stricter.
The new cell reads data that the old cell wrote long ago, perhaps with a previous key.
While the old cell still accepts this key, nobody has decided that the tenant does not need it any more.
After the move such data, links and tokens would stop working, and the control tool cannot see whether there are any.

So decide it before the move.
When nothing needs the key any more, remove it from the old cell too.
Otherwise add it to the new cell.

A way back does not compare the two cells, because the new version may be broken.
But the old database can need every value of `APP_KEY` that the old cell had when the tenant left.
So a way back refuses when the old cell does not know one of them any more.
Then add this key there to `APP_PREVIOUS_KEYS` first.
The command reads the stored description of the old cell, so a restart alone does not help.
Start the same version with this key at another address, and [switch the old cell](#change-a-key) to it with its new description.
When the key is lost, there is no way back with this command.
It does not check the other settings, because they only sign links and tokens.
Such a link or token can stop working when its key was removed after the move.

### When a move fails

Before the switch, every failure brings the tenant back to its old cell with all its data.
The operation is `failed` then, and the same command starts a new move with a new copy.
After the switch, the move only goes forward.

When the process of the command died, use the ID of its operation:

- `operation:retry {id}` brings the tenant back when the switch did not happen, and otherwise it completes the move.
  After the way back it ends as `failed`, so repeat it to start a new move.
- `operation:cancel {id}` does the same, but it starts no new move.
  After the switch it completes the move and says so.

The operation stays `broken` only when the way back or a step after the switch fails, for example because a server does not answer.
The tenant can be closed then, so repair the reason and use one of these commands.
The message says on which side of the switch the move is.

### Bring a tenant back

Use this when the new version does not work with the tenant:

```sh
dotnet run -- tenant:move acme --back --discard-changes
```

**Warning:** This deletes every change in the database of the tenant since the switch.
This includes the security changes that the application stores there, for example:

- A changed password is the old one again.
- A blocked or deleted user can sign in again.
- A right or role that somebody lost is back.
- The entries of the security audit and of the history since the switch are gone.

So write down these changes before, and repeat them as soon as the tenant is open.

Without `--discard-changes` the command changes nothing, and prints the time of the switch.

The tenant gets its old database and its old cell back, and the newer database is deleted.
The old cell must be `active`, with running processes.
The old cell runs the version that it has now, which can be newer than at the time of the move.
When the old database does not have all migrations of this version, the command prints a warning.
Then run `tenant:migrate --tenant=acme` in the old cell as soon as the tenant is open.
The new cell may be broken, but the tenant waits until its processes have no work for it.
Its PostgreSQL server must answer, and the control login must have the admin right on its login.
The command checks this before it closes the tenant.
When the server is gone for good, there is no way back with this command.
The same is true when somebody deleted the newer database by hand.

- What was revoked or used after the switch stays revoked or used.
  This covers revoked tokens, and the grants, clients, codes, refresh tokens, consents and sign-in requests of [OAuth](oauth.md).
  Access that an application got after the switch does not exist in the old database, so its user connects it again.
  An application can also have to connect again when it renewed its token after the switch.
- The command refuses when the old database cannot store such a revocation.
  This happens when it has no table for it, or when somebody changed this table, for example with a trigger.
  It also refuses when the newer database lost such a table, because nobody knows what was revoked there.
- A job that was made after the switch does not run.
  It becomes a failed job with the reason, because the old version may not know it.
  The time of a job comes from the computer that made it.
  So when the clock there is wrong, an older job can be here too, or a newer one can run.
- All other waiting and failed jobs go back to the old cell.

Only the last move can go back, and only while its old database exists.
There is no way back from a way back.
When only the last deletion fails, the tenant already works, and `operation:retry {id}` deletes the newer database.

### Delete the old database

The old database stays after a move, and `server:check` names it.
Delete it when you do not need the way back any more:

```sh
dotnet run -- tenant:drop-copy acme
```

The command deletes the old databases of all moves of the tenant that ended at least 7 days ago, and names the ones that must stay longer.
It never deletes the database that the tenant uses.
The tenant works all the time.
A deletion that began cannot be undone, so `operation:cancel {id}` finishes it.

### Take jobs from another cell

A process that did not answer for 5 minutes counts as ended, and the move goes on without it.
When it wakes up later, it can write a failed job for the old cell, where nobody can run it.
`server:check` names such jobs.
This command gives them to the cell that serves the tenant now:

```sh
dotnet run -- tenant:take-jobs acme
```

It changes only the queue of the waiting and failed jobs, and runs no failed job.
Run `queue:retry` in the cell of the tenant for that.
A job can have done a part of its work before, so read its error first.
The command refuses while the tenant moves.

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
- a cell that does not know the [key with which another cell writes](#change-a-key), or whose keys nobody knows
- an old copy that a move left behind, also when you keep it on purpose for [the way back](#bring-a-tenant-back)
- queued and failed jobs in the queue of another cell, or in a queue that no cell reads, with the [command that takes them](#take-jobs-from-another-cell)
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

## Deploy a new version

A cell gets a new version of its own line, for example `1.4.1` after `1.4.0`, while it serves requests.
A new line such as `1.5` needs a new cell.
The control tool starts and stops no processes: your own deployment tool does.

Do these steps for one cell after the other:

1. Let the new version describe itself, and copy the file to the control tool.

   ```bash
   dotnet run --project app -- cell:describe > cell.json
   ```

   Make a new file for each version.
   An old file without the field `no_transaction` is refused.
2. Check it with the control tool.

   ```bash
   dotnet run -- cell:check cell-a --description=cell.json
   ```

3. Run the migrations with the new version and with `APP_INSTANCE` of the cell.

   ```bash
   PGOPTIONS='-c lock_timeout=3s' dotnet run --project app -- cell:migrate
   PGOPTIONS='-c lock_timeout=3s' dotnet run --project app -- tenant:migrate
   ```

   Each command needs another login:

   - `cell:migrate` needs the login that owns the central tables in `DB_USERNAME`, for example the control login.
     With the login of the cell it fails with `42501`, also when no migration waits.
   - `tenant:migrate` needs the login of the cell in `DB_USERNAME` and `TENANCY_DB_USERNAME`, because this login owns the tables of its tenants.

   With the limit, a migration that waits for a busy table gives up after 3 seconds.
   Without it, all later queries on this table wait behind the migration.
   Repeat the command when this happens.
   A pooler such as PgBouncer can refuse or ignore `PGOPTIONS`, so migrate with a direct connection.
4. Start the web processes of the new version beside the old ones, at a new address.
   They get no requests yet.
5. Replace the workers and the scheduler, as described [below](#workers-and-schedulers).
6. Send the requests to the new version with the control tool.

   ```bash
   dotnet run -- cell:switch cell-a --version=1.4.1 --url=http://cell-a-2.internal:8080 --description=cell.json
   ```

7. When the command says so, stop the old web processes with `SIGTERM`.

### Check a version

`cell:check` changes nothing, and prints every problem that it finds.
It ends with exit code `0` when the version may go to the cell, and with `1` when it may not or when the check is not complete.

It checks these things:

- The cell exists and is not retired, and the version belongs to its line.
- The new version, the running version and the other cells know the key with which each of them writes.
  See [Change a key](#change-a-key).
  The check only warns about a previous key that the new version does not know.
- The control tool knows the keys, jobs and migrations of the running version.
  When its stored description is missing or not complete, start the same version at another address, and switch to it with the output of its `cell:describe`.
- The new version still has all jobs of the running version, because such jobs can wait in the queue.
- All pending migrations are [safe](#safe-migrations), in the central database and in each tenant database of the cell.

The command reads the applied migrations of the tenant databases of all cells, because a database of another cell can be ahead.
So it needs an answer from every server.
A server or a database that does not answer is a problem, and the version must not go to the cell.
Only the database of a tenant that is not finished may be empty or missing.
The check reads only the catalog of a tenant database, and the table `public.migrations` when it is an ordinary table.

The check looks for a name without a schema first in the schema with the name of the login, and then in `public`.
For the central database it uses the login that owns `public.migrations`, and for a tenant database the login of the cell.
It refuses a login or a database with a `search_path` of its own.
It cannot see a `search_path` from `postgresql.conf` or from the connection settings of the application, so do not set one there.

#### One tenant has a migration that nobody knows

A migration of any tenant can mean that a process already uses a new table.
So this line stops the check for all tenants, also when only one database has the row:

```text
The check of the migrations is not complete for tenant 'acme', tenant 'beta': The database 'beta' has the migration '20260101000000_try.sql', but the new version does not have it.
```

The line names the tenant whose database has the row.
Look at the row in this database:

```sql
select name, batch from public.migrations order by batch, name;
```

- When the file was deleted from the application, put it back into the new version.
- When a newer version ran it, deploy that version or a later one.
- When somebody ran it by hand or for a test, make a backup, and undo its change in this database.
  Then delete only its row, with the login of the cell:

  ```sql
  delete from public.migrations where name = '20260101000000_try.sql';
  ```

Do not delete the row while its change is still there, because the check would then trust a wrong list.
Then run `cell:check` again.

#### Before you migrate

The check and the migrations are separate commands, and nothing locks the deployment between them.
From the check until the end of the migrations, do not do these things:

- change a table, type, extension or `search_path` by hand
- run migrations of another version, or deploy another cell
- create or move a tenant

If one of them happened, run `cell:check` again before you migrate.

### Switch the requests

`cell:switch` needs all three options.
It stores the description without the SQL, because the next `cell:check` compares with it.
The command is an [operation](#operations) with these steps:

1. It waits up to 30 seconds until a `serve` process of the new version runs in the cell and the new address answers.
   An answer such as `404` is right, because the request names no tenant.
   A status of `500` or more is wrong, and so is another version in the header `Larasharp-Version`.
   So an application that changes `HttpOptions.BuildVersion` must keep the version that `cell:describe` prints.
   When the answer has no such header, the command only warns, because it cannot tell which version answers.
   It warns when no worker or scheduler of the new version runs.
2. It changes the version, the address and the description of the cell in one transaction.
3. It waits up to 30 seconds until every router uses the new address.
4. It waits 5 more seconds, so requests that a router just sent to the old address can end.
5. It looks at the new processes and the new address once more.

```text
  All routers use http://cell-a-2.internal:8080. The processes of version 1.4.0 at http://cell-a.internal:8080 may stop now.
```

Do not stop an old web process before you see this line.
A request that takes longer than 5 seconds still runs in the old process, and so does an open WebSocket.
So stop the old processes with `SIGTERM`, and give them a stop period longer than your longest request.
A client opens a closed WebSocket again, and then reaches the new version.

When a router does not follow in time, the command fails and names it.
The cell keeps the new version, but this router can still send requests to the old address, so keep the old processes.
Look at the router, and repeat the command.
It then waits again.
The command also fails when the new processes end before the last step.
It then tells you to keep the old processes, and how to switch back.
A router that no longer answers the central database needs no wait, because it refuses all requests until it has read the routes again.
It counts as such a router 30 seconds after its last answer, so a router that was just killed can cost up to 30 seconds.

You can stop the command at any time, and continue with the same command or with `operation:retry {id}`.
`operation:cancel {id}` works only before the second step.
After it, the way back is another switch.

The command writes an address in one form: with a lowercase host, and without a usual port or a slash at the end.
A switch to the version and address that the cell already has changes nothing.
It prints this line, and you must not stop any process because of it:

```text
Cell 'cell-a' already uses version 1.4.1 at http://cell-a-2.internal:8080, so nothing changed.
```

The command refuses this version and address when the description is not the one that the cell has.
To finish an earlier switch, repeat it with its own description.
When the keys, jobs or migrations changed, start the processes at another address and switch to that one.

### Deploy the same version again

You can start the same version again at a new address, for example with other settings.
`cell:switch` accepts it, but it cannot tell the old and the new processes apart, because both report the same version.
So a running old process counts as a new one, and you must check these things yourself:

1. Before `cell:switch`, make sure that the new web processes run, and that the new address leads only to them.
2. Before you stop the old workers and the old scheduler, make sure that new ones run.
   The command does not warn when they are missing.
3. After the command, stop only the processes at the old address.

A higher version number, such as `1.4.2`, needs none of this, so prefer it.

### Go back to the old version

The command prints how to switch back before it changes the cell.
Keep the description of the old version, and let its web processes run or start them again:

```bash
dotnet run -- cell:switch cell-a --version=1.4.0 --url=http://cell-a.internal:8080 --description=old-cell.json
```

The databases keep the migrations of the newer version.
`cell:check` accepts the old version when its migrations are the first ones of each database, in the same order.
Then run no migrations: `cell:migrate` does nothing, and `tenant:migrate` refuses a database that is newer than the version.

When the newer version has new jobs, first stop its scheduler, but let its workers run.
Switch back, and wait until the new jobs are done.
Then stop the new workers and start the old ones.
`cell:check` with the old description names these jobs as a problem, because old workers cannot run them.

### Workers and schedulers

Replace them after the migrations and before `cell:switch`, in this order:

1. Start the new workers.
2. Stop the old workers with `SIGTERM`, and wait until they ended.
3. Start the new scheduler.
4. Stop the old scheduler with `SIGTERM`.

Only the new web processes and the new scheduler create jobs that an old worker does not know.
An old worker fails such a job, so it must end before they start their work.
`cell:switch` refuses to go on while an old worker runs and the new version has new jobs.
New workers know all jobs of the old version, because `cell:check` made sure of it.

Old and new processes can run together in between:

- A job belongs to one worker at a time, whatever the versions of the workers are.
  On `SIGTERM` a worker finishes its job and takes no other one.
- Each scheduler claims a due task before it runs it, so [each task runs once](scaling.md#replacing-a-release).

Give each process a stop period longer than its longest job.
When a worker is killed during a job, another worker runs this job again from its start after [`RetryAfter`](jobs.md).

### Change a key

Every cell must read what every other cell writes, because tenants move between cells.
The first key of a setting writes, and the previous ones only read.
So change `APP_KEY` or `JWT_SECRET` in three rounds, and bring each round to all cells before the next one starts:

1. Add the new key as a previous one, to `APP_PREVIOUS_KEYS` or `JWT_PREVIOUS_SECRETS`.
2. Make the new key the first one, and the old key a previous one.
3. Remove the old key, when no data, link or token needs it any more.
   The old database of a move can still need it, although the current one does not.
   So [a way back](#bring-a-tenant-back) to a cell without this `APP_KEY` is refused.
   Start this round when you do not need the way back any more.

Bring each round with `cell:check` and `cell:switch`, like a new version.
In the third round `cell:check` warns that the running version or another cell still accepts the old key.
Only you know whether something still needs it.

`OAUTH_PRIVATE_KEY` has the same rounds with `OAUTH_NEXT_KEY` and `OAUTH_PREVIOUS_KEYS`.
The commands for them are in [the OAuth guide](oauth.md).

These settings have only one key, so there is no change without an interruption today:

- `FILESYSTEM_KEY`: temporary file links work only in processes with the key that signed them.
- `BROADCAST_WEBSOCKET_SECRET`: a client cannot join a private channel when the web process and the WebSocket server have different secrets.
- `JWT_PRIVATE_KEY`: a process refuses all tokens of another key, so the users must sign in again.

Change such a key in all cells directly one after the other, at a time with few users.
`cell:check` reports this key as a problem each time, and this is the only problem that you may ignore.
`cell:switch` does not compare keys, so it goes on.
Until the last cell has the new key, also move no tenant.

## Safe migrations

During a deploy, the old and the new version of the application use the same databases for a while.
Cells of older versions also share the central database with newer ones.
So before a deploy, `cell:check` reads the SQL of all pending migrations together, and refuses everything that is not on this list:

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
These are the defaults and checks that `alter table` adds, generated columns, indexes, partition keys with their operator classes, and the limits of partitions.
The check accepts only these parts in them:

- Plain values, names of columns, `default`, `array[...]`, `and`, `or`, `not`, `is null`, `case`, `coalesce`, `nullif`, `greatest` and `least`.
- Casts to built-in types and enums.
  A cast to `regclass` or `regconfig` needs a plain text, for example `nextval('order_no'::regclass)`.
- `is json`, and named arguments, for example `make_interval(days => 7)`.
- The usual operators, for example `=`, `<>`, `between`, `in ('a', 'b')`, `like`, `~`, `||`, `->>` and `@>`.
- `current_timestamp` and the like, and the usual built-in functions, for example `now`, `gen_random_uuid`, `uuidv7`, `nextval`, `lower`, `length`, `round`, `date_trunc`, `to_tsvector` and `jsonb_typeof`.
  Write `pg_catalog` in front of the function when the database has its own function with this name.
  Use `gen_random_uuid()` instead of `uuid_generate_v4()`, which belongs to an extension.

Everything else is refused, for example a function of your own or a query.
`create table` only stores its other defaults and checks, so they may use your own functions as long as no pending migration inserts rows.
But a later statement can make PostgreSQL read the checks of the table, and it then runs each call that has only constant arguments, such as `check (a > my_function(1))`.
This happens with `set not null`, with `add primary key`, and with a new partition next to a default partition.
The check does not refuse this, so do not use a slow function in this way.

An insert also runs all defaults, checks, types and policies of the new tables.
So these rules apply when any pending migration has an `insert`:

- The insert lists its rows with `values`, and has no query.
- The rules for expressions apply to the insert and to every part of the new tables.
- The new tables use only built-in types, enums and new types without a domain.
  A type of an extension, such as `citext`, is accepted in a new table that no insert uses.
  An insert uses its own table, the partitions and parents of this table, and each new table that one of them copies or refers to with a foreign key.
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
- An index that `create table (like ... including indexes)` copies from an existing table.
  The check does not read this index, and PostgreSQL runs a call with only constant arguments in it.
- A cast or default operator class of your own that a default, check or index of a new table uses without naming it, when no pending migration inserts rows.
- A function of an extension that PostgreSQL runs without a row, for example to compare the limits of partitions or in `default ('a'::citext = 'b'::citext)`.
  PostgreSQL then also runs a cast of your own from this type, such as `'a'::citext::int`.
- A new schema or table that comes first in the `search_path` of the old version and hides a table with the same name.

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
