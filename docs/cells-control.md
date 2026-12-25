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
