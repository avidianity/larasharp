# Cells: several versions of one application side by side

`Larasharp.Tenancy.Cells` lets one deployment run several cells.
A cell is a complete installation of the application with its own version, processes and settings.
Each tenant of [`Larasharp.Tenancy`](tenancy.md) belongs to one cell, and only that cell works for it.
All cells share one central database.
The processes of a cell can run on several machines.

The package is optional and is not part of `Larasharp.Bootstrap`.
An application without it, or without `APP_INSTANCE`, serves all tenants as before.
The package contains the part that runs inside the application.
The [router](cells-router.md) and the [control tool](cells-control.md) are not part of it, and an application must not reference them.

If you have never used cells, start with the guide [from one application to two cells](cells-guide.md).

## Install

Install [`Larasharp.Tenancy`](tenancy.md#install) with PostgreSQL first.
Then add the package to the application project:

```sh
dotnet add app package Larasharp.Tenancy.Cells
dotnet add app package Larasharp.Queue.Database
dotnet add app package Larasharp.Cache.Redis
```

The application [registers the package by itself](architecture.md#installed-packages), always after `Larasharp.Tenancy`.

Then create the tables:

```sh
dotnet run --project app -- cell:install
dotnet run --project app -- migrate
dotnet run --project app -- tenant:migrate
```

`cell:install` writes one central migration and one tenant migration.
The tables changed before the first release.
So create a development database again when it already ran an older version of these migrations, and run `cell:install` again after you deleted them.
Undo them only when no process uses cells any more, because this also deletes the list of revoked tokens.
Your code does not change.
It works in a cell like in an application without cells.

## Configuration

Each process of a cell needs these settings:

```env
APP_INSTANCE=cell-a
APP_MULTI_SERVER=true
DB_CONNECTION=pgsql
QUEUE_CONNECTION=database
CACHE_STORE=redis
REDIS_CONNECTION=redis.internal:6379
MAINTENANCE_DRIVER=cache
FILESYSTEM_SHARED=true
```

- `APP_INSTANCE` is the name of the cell.
  It also [separates the jobs, cache and channels](scaling.md#several-installations-of-one-application) of the cells.
- `APP_MULTI_SERVER=true` makes the start refuse [drivers that work on one machine only](scaling.md#compatible-drivers).
- `QUEUE_CONNECTION=database` keeps the jobs in the central database, where they can change their cell together with the tenant.
- `FILESYSTEM_SHARED=true` says that all processes of all cells see the same files in `storage/app`.
  Leave it out when you use a [shared driver](scaling.md#compatible-drivers) such as `azure`.
- All cells use the same Redis server, because unique jobs, idempotency keys and rate limits must survive a move.
- All cells use the same `APP_KEY`, JWT keys, OAuth keys, `FILESYSTEM_KEY` and `BROADCAST_WEBSOCKET_SECRET`.
  Change one of them only [as described here](cells-control.md#change-a-key).
  With other keys, the sessions, tokens and encrypted values of a tenant stop working after a move.

Start the workers with `queue:work --tries=3` or [set the attempts in the job](jobs.md).
With the default of one attempt, a job fails when its worker was killed.

For `CACHE_STORE=database`, install `Larasharp.Cache.Database` and grant each cell login read and write access to the central cache tables after migration.

A cell can keep its tenant databases on another PostgreSQL server.
Set `TENANCY_DB_HOST` and `TENANCY_DB_PORT` to the server that the central database names for this cell.
A process with another server does not start.

As soon as the central database has a cell, a process without `APP_INSTANCE` does not start.
A server, worker or scheduler without a name that already runs looks for cells every 5 seconds, and stops itself when it finds one.
Until then it still serves every tenant, so stop all processes without a name before you create the first cell.
No command brings a tenant that exists before the first cell into a cell.
Nobody can serve such a tenant any more, so `cell:create` refuses the first cell while there are open tenants.
A process without a name also stops, or does not start, when its login has no right to read `framework.cells`, because there may be cells then.
If your migrations run with another login and you have no cells yet, stop the application before `migrate`, run `grant select on framework.cells` for its login, and start it again.
When the central database does not answer, a running process continues and writes a warning to its log every minute.
A command starts then, but refuses all work for tenants.
When the database answers but does not let the process read `framework.cells` for one minute, for example because a transaction locks it, the process stops.
A policy of row-level security on `framework.cells` hides the cells from this check without an error, so do not use one there.
A command without a name that already runs, such as `tenant:run`, does not look again.

## What a cell refuses

Each process reads its tenants before it accepts work, and asks the central database every second whether they changed.
A tenant is held while a move brings it to another cell.

- A request for a held tenant or a tenant of another cell gets 503 with `Retry-After`.
- A job of a held tenant waits, and loses no attempt.
- A scheduled task with `PerTenant()` that was due while its tenant was held runs once after the move, in the new cell.
  A task that the application no longer has is deleted one day after it was due.
  A task that is due while the central database does not answer does not run, and nothing repeats it later.
- WebSocket connections of the tenant close, and the clients connect again.
- `tenant:run`, `tenant:migrate` and `tenant:db:seed` work only for the tenants of the cell.
- `tenant:create` works only for a tenant that the central database already assigns to the cell.
- `ITenancy.RunAsync` throws a `TenantUnavailableException`.

Each process uses one more connection to the central database for this, outside of `DB_MAX_POOL_SIZE`.
So slow queries of your application cannot close the cell, and a dead connection is replaced after a few seconds.

When a process gets no answer from the central database, it takes no new work for tenants 15 seconds after the last answer.
It then answers like for a held tenant, and continues by itself when the database is back.
Within these 15 seconds, a request fails with 500 when it needs the central database, for example to find its tenant.
Other machines wait longer than this before they treat the process as gone, and they measure the time with the clock of the database.
A machine that sleeps, or a virtual machine that is suspended, can break this rule.
After the pause, its processes may finish old work and start new work for up to 15 seconds, even if the tenant moved.
The fence still protects the tenant database then, but nothing protects files and other systems.
So do not suspend a machine that runs a cell, and stop its processes before you take a snapshot or move the machine.

## Requests for another cell

A request that reaches the wrong cell, or that arrives during a move, gets 503 with `Retry-After`, and a socket closes with code `4101`.
The caller then tries again, and the cell never opens the database of that tenant.

This also holds on [a host that all tenants share](tenancy.md#one-address-for-all-tenants), whatever names the tenant: a token, a page, the header, a file link, or a webhook or socket key.
The proxy in front of the cells must find the tenant in the same places, and send the request to its cell.
Links, keys and tokens that one cell created work in the next cell after a move.
A JWT from [before the cells](#revoked-tokens) names no tenant, so a shared host answers 401.

## What a move waits for

During a move, PostgreSQL refuses the old cell on the database of the tenant.
This is the fence.

The fence protects only the PostgreSQL database of the tenant.
It does not protect files in shared storage, rows in the central database, Redis, mail, or calls to other systems.
For these, a move waits until the source has no counted work of the tenant.
Requests, jobs, scheduled tasks, sockets, tenant commands and `ITenancy.RunAsync` are counted.
Work that your code starts outside of them is not counted, for example a thread, a `Task.Run` that nobody awaits, or a program of your own.
Such work can still write a file or call another system after the switch.
Start such work as a job.

## Revoked tokens

A cell stores revoked tokens in a database instead of in the cache.
The tokens of a tenant are in its own database, so they stay revoked after a move.
The tokens of central hosts are in the central database, so they are revoked in every cell.
Each token check costs one query there.

A cell cannot see which tokens you revoked in the cache before you started to use cells.
So it refuses every JWT from that time, and each user signs in once more.
For this, each token of a cell has the signed claim `larasharp:revocations` with the value `database`, and a cell refuses tokens without it.
A later move signs nobody out, because every cell uses the same claim.
Your code inside a cell needs no change, because `IJwtTokenService` adds the claim.

A separate service that signs JWTs for the application must name the place itself.
For example, the service can have this class in `app/Tokens/TenantTokens.cs`:

```csharp
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Foundation.Contracts;

namespace MyApp.App.Tokens;

internal sealed class TenantTokens(JwtOptions options)
{
    public string Create(string tenantId, string userId)
    {
        var tokens = new JwtTokenService(options, isolation: new TenantScope(tenantId)) { RevocationPlace = "database" };
        return tokens.CreateToken(new Dictionary<string, object?> { ["sub"] = userId });
    }

    private sealed record TenantScope(string? Current) : IIsolationScope
    {
        public Func<Func<Task>, Task> Capture() => static work => work();
    }
}
```

`tenantId` is the ID of the tenant as lowercase text with hyphens.
Leave `isolation` out for a token of a central host.
You cannot pass the claim to `CreateToken`, because the names that start with `larasharp:` are reserved there.
A service in another language adds `larasharp:revocations` with the value `database`, and `larasharp:scope` with the ID of the tenant.
Such a service must revoke tokens through the application, because a cell checks only its own database.

OAuth always stores its revocations in the database of the tenant, so it needs no setting here.
When [a tenant goes back](cells-control.md#bring-a-tenant-back) to its old database, the control tool copies the revocations of both kinds of tokens there.

A revocation belongs to the transaction in which your code makes it.
When that transaction rolls back, the token is valid again, so revoke tokens outside of it or after it.

## Commands

- `cell:install` adds the migrations of this package.
  `migrations:publish` adds them too, together with those of your other packages.
- `cell:describe` prints the version, key fingerprints, job names and migrations of the application as JSON.
  It never prints a key.
- `cell:migrate` applies the central migrations.
  It does nothing when a cell with a newer version already applied more of them.
  It needs the login that owns the central tables, not the [login of the cell](#database-rights).
- `cell:prepare {move}` checks and migrates the database that a move brings to this cell.

The deployment tools run the last three commands, so you rarely need them yourself.

## Database rights

Give each cell its own PostgreSQL login that cannot change where a tenant belongs.
[`cell:create`](cells-control.md#create-a-cell) creates the login and gives it these rights.
These are all rights that it needs on the framework tables of the central database:

```sql
grant usage on schema framework to cell_a;
grant select, insert, update, delete on framework.jobs, framework.failed_jobs, framework.job_batches,
    framework.job_atomics, framework.revoked_tokens to cell_a;
grant select on framework.cells, framework.cell_routing, framework.tenant_moves, framework.tenants to cell_a;
grant update (status, updated_at) on framework.tenants to cell_a;
grant select, insert, delete on framework.tenant_hostnames to cell_a;
grant select, insert, update (expires_at), delete on framework.tenant_keys to cell_a;
grant select, insert, update, delete on framework.cell_instances, framework.tenant_missed_tasks to cell_a;
```

The login also needs rights on the central tables of your application, and on the `framework.oauth_` tables if they are central.
Run the central migrations with another login that owns the tables, and do not give the cell the right to change them.
After an update that adds a central framework table, compare your rights with this list again.

The login that a cell uses for tenant databases (`TENANCY_DB_USERNAME`) needs these rights on each database:

```sql
revoke all on database acme from public;
grant connect on database acme to cell_a_tenants;
grant usage, create on schema public to cell_a_tenants;
```

It must also own every table, view, sequence, function and type, and the `framework` schema with its tables, because migrations change them.
`cell:prepare` prints an `alter ... owner to` statement for each table, view, sequence, function and type that belongs to another login.
Do not use `reassign owned` for this, because it also changes the owner of other databases.
A migration with `create schema` also needs `create` on the database, even with `if not exists` for a schema that exists.
The migration of [OAuth](oauth.md) and the history migration of a new application are two of them.
`tenant:create` of the application needs a login that can create databases, and this login then owns the new database.
Create the tenant with the [control tool](cells-control.md#create-a-tenant) first, and the login of the cell needs no such right.

## Problems at the start

A long-running process stops with a message that says what to do.
A command starts anyway, because commands such as `migrate` run before the tables exist, and fails with the same message at the first work for a tenant.
The central table `framework.cell_instances` shows every running process with its cell, machine, version and last sign of life.
