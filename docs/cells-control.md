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
```

The settings `DB_*` name the central database.
Add one setting `CONTROL_SERVER_<NAME>` for each other PostgreSQL server that has tenant databases.
Its host and port must be equal to `database_server` of the cells on it.
Write special characters of a password as in a URL, for example `%40` for `@`.
The other settings of the connection, such as `DB_SSLMODE`, are the same for all servers.

The central database never contains a password.

The tool needs a direct connection to each PostgreSQL server, without a connection pooler such as PgBouncer.
Its lock belongs to one connection, and a pooler gives one connection to several processes.
So the tool refuses a pooler for the central database.
The application may still use one.

## Operations

Each command that changes the deployment writes an operation to `framework.operations` first.
Then it runs the operation and shows its steps.
Only one process runs operations at a time, and they run in the order of their creation.
A second command waits, and it shows the result even when the first process did its work.
The same command with the same input joins its unfinished operation instead of starting a second one.

- `control:work` runs waiting operations until it gets a stop signal.
  You need it only when something else than a command writes operations.
- `operation:retry {id}` runs a failed operation again.
  It keeps the ID, and steps that are already done change nothing.

When a process dies, its operation stays `running`.
The next control process continues it before all others.
The error in the table never contains a password.
An unexpected failure stores only its type, and the process that ran it prints the details.
