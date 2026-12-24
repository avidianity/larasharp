# Tenants with their own databases

`Larasharp.Tenancy` lets one application serve many customers and keeps their data apart.
Each customer is a tenant with its own database.
The package finds the tenant of each request, job and command, and then connects, caches, locks and stores files for that tenant only.
The package is optional.
An application without it has no tenancy code, routes or tables.

This is part 1 of the package.
**JWT tokens, OAuth tokens and broadcasting are not yet bound to a tenant.**
A JWT that one tenant issues is also valid on the hostname of another tenant.
There it signs in the user of that tenant who has the same id, with the roles and permissions that the token carries.
Revoking it stops it only inside the tenant that revoked it.
A refresh token works once in each tenant.
`Larasharp.OAuth` reads its tables through `IDatabaseConnection`, so its endpoints do not work on a central host.
Do not use both packages in one application until part 2.
All tenants share the names of broadcast channels.
Read [what part 2 will add](#what-part-2-will-add) before you use them.

## Install

Add the package to the application project:

```sh
dotnet add app package Larasharp.Tenancy
```

The samples use `MyApp` as the name of the application.
Register the provider in `bootstrap/Providers.cs`:

```csharp
using Larasharp.Framework.Tenancy;

new TenancyServiceProvider(),
```

Call `UseTenancy` first in `ConfigureMiddleware` in `bootstrap/Application.cs`:

```csharp
using Larasharp.Framework.Tenancy;

internal static void ConfigureMiddleware(IApplicationBuilder pipeline)
{
    pipeline.UseTenancy();
}
```

The HTTP server does not start without this call.
Register `UseCookies` and every other middleware that uses tenant data after `UseTenancy`.

Then create the central tables and the first tenant:

```sh
dotnet run --project app -- tenant:install
dotnet run --project app -- migrate
dotnet run --project app -- tenant:create acme --name="Acme Inc." --hostname=acme.example.com --time-zone=Europe/Paris
```

`tenant:install` writes a migration for the driver of the default connection to `database/migrations/<driver>` and creates the tenant folders.
It also copies the history migration of a new application to the tenant migrations.
Run it again after you change the driver.

## Configuration

Set these variables in `.env`:

- `TENANCY_CENTRAL_HOSTS`: comma-separated hostnames that serve central routes, such as `admin.example.com`.
- `TENANCY_HEADER`: a request header that holds a tenant code.
  It is off by default.
- `TENANCY_CACHE_SECONDS`: how long one server remembers a tenant lookup, 5 by default.
- `TENANCY_CACHE_MAX_ENTRIES`: the most lookups that one server remembers, 10000 by default.
- `TENANCY_PAUSE_RETRY_AFTER_SECONDS`: the `Retry-After` value for a paused tenant, 30 by default.
- `TENANCY_DB_PREFIX`: the text before the tenant code in the name of a new database, `tenant_` by default.
- `TENANCY_DB_MAX_POOL_SIZE`: the most connections that one server opens to one PostgreSQL tenant database, 10 by default.
- `TENANCY_DB_IDLE_SECONDS`: how long the connection pool of an unused tenant stays open, 300 by default.
- `TENANCY_DB_HOST`, `TENANCY_DB_PORT`, `TENANCY_DB_USERNAME` and `TENANCY_DB_PASSWORD`: the PostgreSQL server of the tenant databases.
  Each one defaults to the value of the central connection.
  The application reads them at start, so restart it after a password change.
- `TENANCY_SQLITE_DIR`: the folder of the SQLite tenant files, `database/tenants` by default.

Code replaces these values with `new TenancyServiceProvider(tenancy => { ... })`.

On PostgreSQL, the database user needs the `CREATEDB` privilege to run `tenant:create`.
Plan the connection limit of the PostgreSQL server for the number of servers and workers, times the active tenants, times the pool size.

## Folders

- `database/migrations/<driver>` holds the central migrations, including the tables of the package, the jobs and the failed jobs.
- `database/tenant/migrations/<driver>` holds the migrations that run in every tenant database.
- `database/tenant/queries/<driver>` holds the SQL files that `ExecuteFileAsync` and `QueryFileAsync` find inside a tenant.
- `database/tenant/seeders` holds the classes that implement `ITenantSeeder`.
  `tenant:create --seed` and `tenant:db:seed` run the class named `DatabaseSeeder`, so call your other seeders from it.
- `database/tenants` holds the SQLite tenant files.
  Keep it out of version control.

To translate the PostgreSQL files of both databases into SQLite files, read [SQL translation](sql-translation.md#tenant-databases).

A new application copies `database/tenant/**/*.sql` to its output.
Add the same `Content` items to the project file of an older application.

## The current tenant

Code that injects `IDatabaseConnection`, `CacheStore`, `StorageDisk` or `QueueManager` and uses it within one request, job or command needs no change.
Code that keeps such an object, for example in a singleton or a static field, must resolve it again inside each tenant.
`IDatabaseConnection` is always the database of the current tenant.
Without a tenant it throws `NoCurrentTenantException`, so tenant data never reaches the central database by mistake.

Inject `ITenancy` to read the tenant or to change it.
This action in `app/Modules/Orders/Actions/CountOrders.cs` counts the orders of any tenant:

```csharp
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace MyApp.App.Modules.Orders.Actions;

internal sealed class CountOrders(ITenancy tenancy, ITenantStore tenants)
{
    public async Task<long> InAsync(string code)
    {
        var tenant = await tenants.FindByCodeAsync(code) ?? throw new InvalidOperationException($"Tenant '{code}' does not exist.");
        return await tenancy.RunAsync(tenant, static services =>
            services.GetRequiredService<IDatabaseConnection>().ScalarAsync<long>($"select count(*) from orders"));
    }
}
```

- `Current` is the tenant or null, and `Required` throws `NoCurrentTenantException` without one.
- `RunAsync` and `RunCentralAsync` create a new service scope and restore the previous tenant afterwards.
  Resolve services from the provider that they pass to the action.
- The log context, visible and hidden, belongs to one tenant or to central work.
  A change of tenant starts with an empty context that holds only the new `tenant` code.
  It continues the same trace in a new span, `tenancy.switch`, without the baggage and tags of the outer span.
  Only the visible keys `request_id` and `trace_id` follow the work, so never store tenant data in them.
  `RunAsync` for the current tenant keeps the context, and the outer context returns unchanged afterwards.
- A connection that was resolved for one tenant throws `TenantScopeMismatchException` when it is used inside another, or without a tenant.
- A cache store or disk that was resolved for one tenant throws `IsolationScopeMismatchException` there.
  Only a cache lock can be released from anywhere, because it needs the owner token.
- `IDatabaseManager.Connection()` without a name, also through `ServiceScope.Services.Database`, is the connection of the current tenant.
  It throws `NoTenantConnectionException` when the tenant has no live service scope, and never uses the central database instead.
  Without a tenant it is the central connection.
- `IDatabaseManager.Connection("name")` is always the connection with that name, and `IDatabaseManager.CentralConnection()` is always the central one.
- Inject `ICentralDatabase` to reach the central database, in central routes and from inside a tenant.
- `ITenantStore` reads tenants from the central database on every call.

The signed-in user belongs to the tenant of the request.
Work that you start in another tenant or without a tenant acts as a guest, and its database transactions record no actor of the first tenant.
`IHttpContextAccessor.HttpContext` still returns the same request there, so do not read the user from it in such work.
Scopes that you open with `ILogger.BeginScope`, `CultureInfo.CurrentCulture` and OpenTelemetry's `Baggage.Current` follow the .NET flow into another tenant.
Close or replace them yourself when they hold data of one tenant.

The callbacks of `Response.OnStarting` and `Response.OnCompleted` run in the tenant that registered them.
The services of the tenant have ended when `OnCompleted` runs, so resolve services from `HttpContext.RequestServices` inside the callback.

`NpgsqlDataSource` is always the central database, so do not inject it for tenant data.

The background refresh of `CacheStore.FlexibleAsync` runs inside the tenant that asked for the value.
Use the overload whose factory receives the services, because the services of the request have ended by then.

A transaction belongs to the tenant, or to the central application, that opened it.

- Work of the same tenant joins the open transaction.
  Its jobs, mail, notifications, broadcasts and `[AfterCommit]` listeners wait for the commit, run inside that tenant, and never run after a rollback.
- Work of another tenant, or central work, uses its own connection and does not wait.
  A rollback of the first transaction does not undo it.
  This includes data that you write through `ICentralDatabase` inside `RunCentralAsync`.
- Work that returns to the first tenant joins its transaction again.
- `transaction.AfterCommit` and `transaction.AfterRollback` throw `IsolationScopeMismatchException` when another tenant calls them.

Nested central work inside a central transaction still joins it.
Do not change a row in a nested tenant or central call that the open transaction has already changed in the same database.
The nested call waits for the lock of the outer one, and the outer one waits for the nested call.

Work that you start yourself with `Task.Run` keeps the tenant, but not the services of the request.
Work that starts from a timer or a hosted service has no tenant.
Call `ITenancy.RunAsync` in both cases.

A tenant that moves to another database uses it from the next service scope of a server, after at most `TENANCY_CACHE_SECONDS`.
A lost tenant database makes every request of that tenant fail with an error that names the tenant and the database, until you restore it.
`tenant:migrate` and `tenant:db:seed` refuse a database that is lost or that belongs to another tenant, and never create an empty one in its place.

## Requests

The hostname of a request selects the tenant.

- A hostname in `TENANCY_CENTRAL_HOSTS` serves only central routes.
  Every other route answers 404 there.
- A hostname of a tenant serves every route except the central ones.
- An unknown hostname, and one of a closed tenant, answers 404.
- A paused tenant answers 503 with `Retry-After`, and a tenant that is not ready yet answers 503.

Mark the routes that belong to no tenant with `[CentralRoute]` on a controller or an action, or with `.CentralRoute()` on a mapped endpoint.
Mark your own health check with `[HealthRoute]` or `.HealthRoute()`.
It then runs without a tenant on every host.
The framework maps no health check itself.
Write one in `app/Http/Controllers/ReadinessController.cs`:

```csharp
using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Mvc;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace MyApp.App.Http.Controllers;

internal sealed class ReadinessController(ICentralDatabase central) : Controller
{
    [HttpGet("/health/ready")]
    [HealthRoute]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        await central.Connection.ScalarAsync<int>($"select 1", cancellationToken);
        return Ok(new { status = "ready" });
    }
}
```

The application finds only controllers that derive from the `Controller` class of the framework.
A health route that asks for `IDatabaseConnection` gets `NoCurrentTenantException`, because it has no tenant.

During development, add `localhost` to `TENANCY_CENTRAL_HOSTS`, or give it to a tenant with `tenant:hostname`.

Only turn on `TENANCY_HEADER` behind a proxy that you control and that removes the header from outside requests.
Otherwise a caller can choose the tenant.
A header that names another tenant than the hostname answers 400, and one with an unknown code answers 404.
Central hosts ignore the header.

A caller can send many random hostnames, and each new one costs a query on the central database.
Let the proxy accept only your hostnames, or set `AllowedHosts`.

Implement `ITenantResolver` and register it to find the tenant in another way.
Every resolver runs, and two that find different tenants answer 400.

## Jobs

A job runs in the tenant that dispatched it.
This includes chains, batches, queued listeners, queued mail, notifications and retries of failed jobs.
All tenants share the queue tables in the central database or in Redis, so one worker serves every tenant.

- The worker postpones the job of a paused tenant without using one of its attempts.
  A deadline from `RetryUntil` still passes, and a long pause can outlast the lock of a unique job.
- The job of a closed or deleted tenant fails and goes to the failed jobs.
  The worker does not call the `FailedAsync` method of such a job, because that method would run without its tenant.
- When the central database does not answer, the worker postpones the job for 30 seconds.
- The `sync` connection runs the job at once and throws when the tenant is not active.
- A seeder of `tenant:create --seed` runs inside the new tenant.
  Its `sync` jobs run at once, and its queued jobs wait until the tenant is active.
- Dispatch from `RunCentralAsync` to run a job without a tenant.

The queue tables are in the central database, so a job cannot join a transaction of a tenant database.
The queue publishes a job of the same tenant after the tenant transaction commits, and publishes nothing after a rollback.
When transactions of the tenant and of `ICentralDatabase` are nested, the job waits only for the innermost open one.
A rollback of the outer transaction does not withdraw a job whose inner transaction has committed.
A job of another tenant, or of the central application, does not wait for that transaction: the queue publishes it at once.
A crash between the commit and the publication loses the job.

A scheduled task runs without a tenant.
Loop over `ITenantStore.ListAsync` and call `RunAsync`, or dispatch one job inside each tenant.

## Commands

- `tenant:install` adds the central migration and the tenant folders.
- `tenant:list` shows the tenants.
- `tenant:create {code} --name= --hostname= --time-zone= [--seed]` creates the tenant, its database and its tables.
  Run it again with the same values to continue after a failure.
- `tenant:pause {code}` and `tenant:resume {code}` stop and start the requests and jobs of a tenant.
- `tenant:close {code}` closes a tenant permanently and keeps its database.
- `tenant:hostname {code} [--add=] [--remove=]` shows, adds or removes hostnames.
- `tenant:migrate [--tenant=] [--pretend] [--no-history-check] [--force]` migrates one tenant, or every active and paused tenant.
- `tenant:migrate:status [--tenant=]` shows the state of the migrations.
- `tenant:migrate:rollback [--tenant=] [--step=] [--pretend] [--force]` reverts migrations.
- `tenant:db:seed [--tenant=] [--class=] [--force]` runs one tenant seeder.
  Without `--class` it runs the seeder named `DatabaseSeeder`, or else `database/tenant/queries/<driver>/seed.sql`.
  `--class=OrderSeeder` runs another one.
- `tenant:run {code} {command*}` runs another command inside a tenant.
  Put `--` before a command that has options: `tenant:run acme -- make:report --month=5`.

`tenant:run` refuses the commands `migrate`, `serve`, `down` and `up`, and every command that starts with `migrate:`, `db:`, `tenant:`, `queue:` or `schedule:`, because they work on the whole application.
Your own command `migrate-orders` runs.
Run `migrate` and `tenant:migrate` in each deployment.
Other servers notice a paused, resumed or closed tenant, or a changed hostname, after at most `TENANCY_CACHE_SECONDS`.

## Adding a hostname

1. Point the DNS record of the hostname at your proxy or load balancer, and add a certificate for it.
2. Run `tenant:hostname acme --add=orders.acme.example`.
3. Open the hostname.
   A server that already answered 404 for it needs up to `TENANCY_CACHE_SECONDS` to notice the change.
4. Run `tenant:hostname acme --remove=acme.example.com` when nobody uses the old hostname.

One hostname belongs to one tenant.
Do not add the hostname of a tenant to `TENANCY_CENTRAL_HOSTS`.

## Tests

A test request to `127.0.0.1` answers 404, because that host belongs to no tenant.
This includes the tests that `make:controller` writes.
Call `ForTenant` on the test client to send its requests to the first hostname of a tenant, as in `tests/Feature/Modules/Orders/ShowOrderTests.cs`:

```csharp
using Larasharp.Framework.Testing;
using MyApp.Tests.Support.Http;
using Xunit;

namespace MyApp.Tests.Feature.Modules.Orders;

public sealed class ShowOrderTests
{
    [Fact]
    public async Task EmptyIdReturnsValidationError()
    {
        await using var app = TestApi.Create();
        var client = (await app.StartTestClientAsync(TestApi.Cancellation)).ForTenant("acme");
        (await client.GetJsonAsync("/orders/show-order/" + Guid.Empty, TestApi.Cancellation))
            .AssertUnprocessable()
            .AssertJsonValidationErrors("id");
    }
}
```

- The tenant must exist in the central database that the tests use.
  Create it once with `tenant:create`, with the environment of the tests.
- `ForHost("admin.example.com")` sends the requests to a central host.

## File URLs

`TemporaryUrl` and `Url` link to a hostname of the current tenant, and keep the scheme, the port and the path of `FILESYSTEM_URL`.
Inside a request they use the host of that request when it belongs to the current tenant.
In jobs, mail and commands, and for another tenant than the one of the request, they use the first hostname that the tenant received.
`tenant:hostname {code}` shows that hostname first.
A tenant without a hostname gets a `TenancyException` that names the command to add one.

- A link opens on every hostname of its tenant, and on no other tenant.
- `TemporaryUrl` always uses the tenant's hostname, because only your own download route can check its signature.
- `Url` changes only when your application serves the host of `FILESYSTEM_URL`: `localhost`, the host of `APP_URL`, a host in `TENANCY_CENTRAL_HOSTS`, or a hostname of the current tenant.
  Every other host is a CDN or a public bucket, and stays.
- `DirectTemporaryUrl` returns the URL of an external store unchanged.
- A file that you save without a tenant keeps the host of `FILESYSTEM_URL`.
  Mark its download route with `[CentralRoute]`.

## What is separate for each tenant

- The database, its migrations and its seeders.
- Cache values and cache locks.
  `cache:clear` clears only the current tenant, or only the central values without a tenant.
- Files, temporary file URLs and signed URLs.
  Each tenant has its own folder on the disk, and `StorageDisk.Url` includes that folder.
- The notifications in `MemoryNotificationStore`.
  Your own `INotificationStore` must save through the `IDatabaseConnection` of the current scope.
- Encrypted cookies.
- Rate limits and idempotency keys.
- The locks of unique jobs, `WithoutOverlapping`, job rate limits, schedules and `--isolated` commands.
- The tenant code in log entries.
- The limits for repeated error reports, so an error of one tenant never hides the same error of another.

## What all tenants share

- The central database, the queues, the failed jobs and the batches.
- Maintenance mode, `queue:restart` and `schedule:interrupt`.
- `APP_KEY` and the rest of the configuration, including the mail account.
- JWT and OAuth tokens, and broadcasting channels, until part 2.
- Everything that you store through Redis, `IAtomicStore` or an `ICacheDriver` directly, and in static or singleton state.
  Add the tenant to such keys yourself, or use `CacheStore`.

## What part 2 will add

- JWT and OAuth tokens that are valid only for the tenant that issued them.
- Broadcasting channels that are separate for each tenant.
- Schedules that run once for each tenant.
- A test helper that finds leaks between tenants in your own code.

Until then, do not issue JWT or OAuth tokens to users of more than one tenant, and put the tenant code in the name of every broadcast channel.
