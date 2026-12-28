# Tenants with their own databases

`Larasharp.Tenancy` lets one application serve many customers and keeps their data apart.
Each customer is a tenant with its own database.
The package finds the tenant of each request, job and command, and then connects, caches, locks and stores files for that tenant only.
The package is optional.
An application without it has no tenancy code, routes or tables.

Read [what all tenants share](#what-all-tenants-share) before you put it into production.

## Install

Add the package to the application project:

```sh
dotnet add app package Larasharp.Tenancy
```

The samples use `MyApp` as the name of the application.
The application [registers the package by itself](architecture.md#installed-packages).

Call `UseTenancy` first in `ConfigureMiddleware` in `bootstrap/Application.cs`:

```csharp
using Larasharp.Framework.Tenancy;

internal static void ConfigureMiddleware(IApplicationBuilder pipeline)
{
    pipeline.UseTenancy();
}
```

The HTTP server does not start without this call, or when the call is only inside a branch of `Map` or `UseWhen`.
Register `UseCookies` and every other middleware that uses tenant data after `UseTenancy`.
The server also does not start when one of these calls comes before `UseTenancy`, in the main pipeline or in a branch:

- `UseCookies`, `UseLarasharpAuthentication` and `UseBroadcastingSocketId`.
- `MapBroadcastingAuth`, `MapBroadcastingWebSockets`, `MapOAuth` and `MapMcpServer`.
- `UseAuthentication` and `UseAuthorization` of ASP.NET Core, in the main pipeline only.

The check knows only middleware that declares its need.
Declare it in the method that adds your own middleware, and an application without tenants ignores it:

```text
using Larasharp.Framework.Foundation;

app.NeedsIsolationScope("UseCustomerTheme").UseMiddleware<CustomerThemeMiddleware>();
```

Your other middleware, and your own routes in a branch, run without a tenant when they come before `UseTenancy`.

Then create the central tables and the first tenant:

```sh
dotnet run --project app -- tenant:install
dotnet run --project app -- migrate
dotnet run --project app -- tenant:create acme --name="Acme Inc." --hostname=acme.example.com --time-zone=Europe/Paris
```

`tenant:install` writes a migration for the driver of the default connection to `database/migrations/<driver>` and creates the tenant folders.
It also copies the history migration of a new application to the tenant migrations.
Run it again after you change the driver.
`migrations:publish` writes only the migration, without the folders and the history migration.

## Configuration

`TenancyOptions` reads the environment for the application, router and control tool.
Use `config.Settings.Change<TenancyOptions>` in the application to change a value before startup.
The callback on `TenancyServiceProvider` runs last.
Run `config:show tenancy` to inspect the variables with the database password hidden.

Set these variables in `.env`:

- `TENANCY_CENTRAL_HOSTS`: comma-separated hostnames that serve central routes, such as `admin.example.com`.
- `TENANCY_SHARED_HOSTS`: comma-separated hostnames that serve all tenants, such as `api.example.com`.
  It is off by default, and each tenant then needs its own hostname.
  Read [one address for all tenants](#one-address-for-all-tenants).
- `TENANCY_HEADER`: the name of a request header that holds a tenant code, such as `X-Customer`.
  It is off by default.
  Its [two uses](#the-tenant-header) have different rules.
- `TENANCY_CACHE_SECONDS`: how long one server remembers a tenant lookup, 5 by default.
- `TENANCY_CACHE_MAX_ENTRIES`: the most lookups that one server remembers, 10000 by default.
- `TENANCY_PAUSE_RETRY_AFTER_SECONDS`: the `Retry-After` value for a paused tenant, 30 by default.
- `TENANCY_DB_PREFIX`: the text before the tenant code in the name of a new database, `tenant_` by default.
- `TENANCY_DB_MAX_POOL_SIZE`: the most connections that one server opens to one tenant database, 10 by default.
- `TENANCY_DB_IDLE_SECONDS`: how long the connection pool of an unused tenant stays open, 300 by default.
- `TENANCY_DB_HOST`, `TENANCY_DB_PORT`, `TENANCY_DB_USERNAME` and `TENANCY_DB_PASSWORD`: the database server of the tenant databases.
  Each one defaults to the value of the central connection.
  The application reads them at start, so restart it after a password change.
- `TENANCY_SCHEDULE_PARALLELISM`: how many tenants one scheduler serves at the same time, 4 by default.

On SQLite, `DB_SQLITE_DIR` sets the folder of the SQLite tenant files (`database/tenants` by default); see [SQLite configuration](database.md#sqlite-configuration).

Code replaces these values with `new TenancyServiceProvider(tenancy => { ... })` in `bootstrap/Providers.cs`.
This provider then takes the place of the one that the package registers.

On PostgreSQL, the database user needs the `CREATEDB` privilege to run `tenant:create`.
Plan the connection limit of the PostgreSQL server for the number of servers and workers, times the active tenants, times the pool size.

## Folders

- `database/migrations/<driver>` holds the central migrations, including the tables of the package, the jobs and the failed jobs.
- `database/tenant/migrations/<driver>` holds the migrations that run in every tenant database.
- `database/tenant/queries/<driver>` holds the SQL files that `ExecuteFileAsync` and `QueryFileAsync` find inside a tenant.
- `database/tenant/seeders` holds the classes that implement `ITenantSeeder`.
  `tenant:create --seed` and `tenant:db:seed` run the class named `DatabaseSeeder`, so call your other seeders from it.
- `database/tenants` holds the SQLite tenant files, unless `DB_SQLITE_DIR` names another folder.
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
- A hostname in `TENANCY_SHARED_HOSTS` serves the same routes for [all tenants](#one-address-for-all-tenants).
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

A caller can send many random hostnames, and each new one costs a query on the central database.
Let the proxy accept only your hostnames, or set `AllowedHosts`.
On a shared host this does not help against random origins and codes, so [limit the requests there](#limit-requests-at-the-proxy).

Implement `ITenantResolver` and register it to find the tenant in another way.
Every resolver runs, and two that find different tenants answer 400.
If your resolver can find different tenants for the same address, add that host to `TENANCY_SHARED_HOSTS`.
Only shared hosts keep the response caches and cookies of tenants apart.

### The tenant header

`TENANCY_HEADER` is one setting with two uses:

- On a shared host, any client may send the header.
  It only selects a tenant, like a hostname does, and the user must still sign in there.
- Without shared hosts, the header is for a proxy that you control, for example one that receives a hostname the application does not know.
  The application cannot tell who set the header.
  The proxy must therefore remove it from every outside request before it sets its own value, or any caller can choose the tenant.

An application with shared hosts ignores the header on a host that is neither shared nor a hostname of a tenant, and answers 404.
Add such a host to `TENANCY_SHARED_HOSTS`, also when only your proxy uses it.

On the hostname of a tenant, a header that names another tenant than the hostname answers 400, and one with an unknown code answers 404.
Central hosts ignore the header.

## One address for all tenants

All tenants can share one address, for example for an API.
Hostnames of tenants keep working next to it.

```text
TENANCY_SHARED_HOSTS=api.example.com
TENANCY_HEADER=X-Customer
```

A request to a shared host names its tenant in one of these ways:

1. The access token in `Authorization: Bearer`, from the [`jwt`](jwt.md) or the [`oauth`](oauth.md) guard.
   Clients that send a token need nothing else.
2. `Origin`, when a page on a hostname of the tenant sends the request.
   The browser adds it.
   Any other origin, and `null`, names no tenant.
3. The header in `TENANCY_HEADER`, with the code of the tenant.

An opaque API key or a token of an external service does not name a tenant, so such a client must also send `Origin` or the header.
Sign-in and refresh requests have no valid access token, so a client without a tenant's page must send the header there.
Browsers leave out `Origin` in links, images and most `GET` requests to their own host.

- Sources that name different tenants answer 400.
- A request that names no tenant answers 400 with the code `tenant_required`, and the message lists the ways above.
- An access token that is invalid, expired or central names no tenant, and answers the usual 401.
  The application checks the signature before it looks for the tenant, so the answer does not tell whether a tenant exists.
- Central routes answer 404, health routes run without a tenant, and paused and closed tenants answer as on their hostname.
  Only the `Origin` of a closed tenant is ignored, like an unknown one.
- A host cannot be central and shared, and `tenant:hostname` refuses a shared host.
  A tenant that already has the hostname of a new central or shared host loses its use there, also for links.
  Remove it with `tenant:hostname <code> --remove=<hostname>`.

### Limit requests at the proxy

Each new origin or tenant code costs a query on the central database, and the application counts requests only after it knows the tenant.
The same is true for each random [key](#links-webhooks-and-sockets-on-a-shared-host) in a webhook or socket address, and for each random tenant in a file link without a signature.
A link with a wrong signature costs no query.
Limit the requests of each client address to a shared host at the proxy.
A list of allowed hostnames does not help, because all these requests use the same one.

### Browsers on another origin

A page on `acme.example.com` that calls `api.example.com` needs CORS.
Call `UseCors` before `UseTenancy`:

```text
pipeline.UseCors();
pipeline.UseTenancy();
```

The browser first sends a preflight request, which has no token and no tenant header.
In this order, the CORS policy answers it without a tenant, and the page can also read the errors of `UseTenancy`.

### Caches

Every answer of a shared host lists the sources of the tenant in `Vary`, and is `private`.
Shared caches, such as a CDN, therefore do not store it, even when your code sets `public` or `s-maxage`.
Headers for one product, such as `CDN-Cache-Control`, stay as you set them, so do not use them on a shared host.

Use output caching to store answers on the server.
Call `UseOutputCache` after `UseTenancy`, and each tenant has its own entries.
Before `UseTenancy` it stores nothing on a shared host.
`UseResponseCaching` stores nothing there either, and answers 500 before `UseTenancy`.

### Cookies

Prefer access tokens on a shared host.
Cookies also work, and those of two tenants cannot mix.
In the browser, the name of each cookie ends with the ID of its tenant.
Your code reads and writes the usual names, and sees only the cookies of the current tenant.
JavaScript sees the long names.
A cookie that middleware sets before `UseTenancy` keeps its name, and only such middleware can read it.
That middleware must set the cookie before it calls `next`, because a later one gets the long name.
A cookie does not name the tenant, so each request still needs one of the three sources.

### Addresses and OAuth

Links that the application creates use a hostname of the tenant: the one in `Origin`, or else its first one.
A tenant without a hostname still gets an error for them.

OAuth sign-in, its consent page and its metadata stay on the hostname of each tenant, and answer 404 on a shared host.
Give every tenant that uses OAuth a hostname.
Its access tokens then also work on the shared host.
A token that was issued on another hostname than the first one works there only when `Origin` has that hostname.
MCP servers with OAuth also need the hostname of the tenant, because clients compare the address with the metadata.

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
On SQLite, a central write transaction can block a dispatch from a tenant scope that needs another central writer.
If the transaction stays open past the busy timeout, the dispatch fails with `SQLite Error 5: 'database is locked'`.
Commit the central write transaction before dispatching that job.
A crash between the commit and the publication loses the job.

## Schedules

A scheduled task runs once, without a tenant.
Add `PerTenant()` to run it once for each active tenant, inside that tenant.
This `Register` method in `routes/ConsoleRoutes.cs` counts the orders of each tenant at six in the morning:

```csharp
using Larasharp.Framework.Cache;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;

internal static void Register(Schedule schedule)
{
    schedule.Call("count-orders", static async (services, token) =>
    {
        var count = await services!.GetRequiredService<IDatabaseConnection>().ScalarAsync<long>($"select count(*) from orders", token);
        await services!.GetRequiredService<CacheStore>().PutAsync("orders.count", count, TimeSpan.FromDays(1));
    }).PerTenant().DailyAt("06:00");
}
```

- The time expression uses the time zone of the tenant.
  `Timezone(...)` on the task sets one time zone for all tenants.
  A tenant with an unknown time zone is reported and skipped, and the task never uses UTC instead.
- Each tenant has its own locks for `WithoutOverlapping` and `OnOneServer`.
- A failure in one tenant is reported, and the other tenants still run.
- Paused, provisioning and closed tenants are skipped.
  The scheduler reads the list of tenants on every pass, so a new tenant joins without a restart.
  It reads the status of the tenant again before each task, so a tenant that stops during a pass runs no more tasks.
- When the clock changes, a local time that does not exist is skipped, and one that occurs twice runs twice.
  Tasks without a tenant behave in the same way.
- `TENANCY_SCHEDULE_PARALLELISM` limits how many tenants run at the same time.
  The tasks of one tenant run one after another, and its idle connections close afterwards.
- `Schedule.Call` and `Schedule.Command` run inside the scheduler, and have no timeout.
  A pass ends only when all of its tasks end, so one task that hangs in one tenant stops the central tasks and the tasks of all other tenants.
  Let a `PerTenant()` task dispatch a job: `schedule.Job(() => new CountOrders()).PerTenant()`.
  The queue workers then do the work inside the tenant, and stop the job at its [timeout](jobs.md).
- `PerTenant()` refuses the commands that `tenant:run` refuses.
- `schedule:list` shows such a task once, for `each tenant`.
- `schedule:test` runs it at once in every active tenant.
- `schedule:clear-cache` also removes the locks of every active and paused tenant.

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

`tenant:run` refuses the commands `migrate`, `serve`, `down` and `up`, and every command that starts with `migrate:`, `db:`, `tenant:`, `cell:`, `queue:` or `schedule:`, because they work on the whole application.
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
Do not add the hostname of a tenant to `TENANCY_CENTRAL_HOSTS` or `TENANCY_SHARED_HOSTS`.

## Tokens

A JWT or an OAuth access token belongs to the tenant that issued it.
It carries the tenant in the signed claim `larasharp:scope`.

- A token of one tenant is refused in another tenant and on a central host.
- A token without the claim is a central token, and every tenant refuses it.
- Refresh tokens, their revocation and the detection of a reused token follow the same rule.
- The refusal is the usual 401, and does not say that the token belongs to another tenant.
- A custom claims factory cannot add, change or remove the claim.
- A token of a paused tenant works again after `tenant:resume`.

[MCP servers](mcp.md) and the WebSocket endpoints use the same guards, so the same rules apply there.
The default token store separates the revoked tokens of the tenants.
Your own `ITokenRevocationStore` must do that itself.

## OAuth

With [`Larasharp.OAuth`](oauth.md), each tenant is its own authorization server.
Its clients, codes, consents, registrations and tokens are in the tenant database, so another tenant does not know them.

1. Register both providers.
2. Run `oauth:install`, which writes the OAuth migration to `database/tenant/migrations/<driver>`, and creates one signing key.
3. Run `tenant:migrate` for the tenants that already exist.
   `tenant:create` creates the tables of a new tenant.
4. Run the other commands inside a tenant: `tenant:run acme -- oauth:client "Portal" --public --redirect=https://portal.example.com/callback`.
   `oauth:keys` runs without a tenant.

The host of `OAUTH_ISSUER`, of the consent page and of each local resource becomes the hostname of the request.
Their scheme, port and path stay.
Serve the consent page on every hostname of a tenant, because its cookie belongs to one host.
An MCP server names the issuer of the tenant only when the host in `AuthorizationServer(...)` is the host of `APP_URL`, `localhost`, or a host in `TENANCY_CENTRAL_HOSTS` or `TENANCY_SHARED_HOSTS`.
Any other host is an external authorization server, and stays.

- The OAuth endpoints and the metadata documents answer 404 on central hosts.
- Each hostname of a tenant is its own issuer.
  A token works only on the hostname that issued it.
- When you remove a hostname, its tokens stop working, and its refresh tokens answer `invalid_grant`.
  The user approves the client again on the new hostname.
- All tenants share the signing key, so `/oauth/jwks` publishes the same keys everywhere.
  The signature alone does not name the tenant.
  An API outside this application that accepts these tokens must do three things:
  - Map `iss` to exactly one known tenant.
  - Refuse every other issuer.
  - Compare the claim `larasharp:scope` with the ID of that tenant, because a hostname can move to another tenant before a token expires.
- The server does not start when the OAuth migration is only in `database/migrations`.
  The error names the commands to run.

## Broadcasting

Channels belong to the tenant that uses them.
The application, Laravel Echo and pusher-js use the plain name, such as `orders.1`.

- A socket gets its tenant from the hostname when it connects, and keeps it until it closes.
  On a shared host, [the application key names the tenant](#links-webhooks-and-sockets-on-a-shared-host).
  Channel authorization callbacks run inside that tenant.
- An event reaches only the sockets of its tenant, on every server.
  This includes presence members, whispers and events from queued jobs.
- An event without a tenant reaches only sockets that connected through a central host.
- The signature of a private channel and the key of an encrypted channel are different for each tenant.
- The `redis` driver publishes to a channel name that contains the encoded tenant.
- The `pusher` and `reverb` drivers send to one application at another service, which does not know tenants.
  They throw an exception inside a tenant.
  Your own `IBroadcastDriver` must separate the channels itself.

Call `UseWebSockets` before `UseTenancy`, and `UseBroadcastingSocketId` after it.
To accept sockets on a central host as well, map the endpoints a second time with another path and `.CentralRoute()`.

Open sockets of a tenant that stops working close within `TENANCY_CACHE_SECONDS`, or one second if that is more:

- Code `4101` closes the sockets of a paused tenant.
  The official client tries again after a delay, and connects after `tenant:resume`.
- Code `4003` closes the sockets of a closed or deleted tenant.
  The official client does not try again.

Sockets stay open when the central database does not answer.
A socket also stays open when you remove the hostname that it used, because it still belongs to the same tenant.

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
- `ForHost("api.example.com").ForTenant("acme")` sends them to a host in `TENANCY_SHARED_HOSTS`.
  The client names the tenant with `TENANCY_HEADER`, or else with `Origin`.
  A tenant without a hostname uses the first shared host by itself.

### Finding leaks

`TenantLeak` runs an action in one tenant and then in another one, and fails when data crosses.
Create a second tenant for it, with the environment of the tests:

```sh
dotnet run --project app -- tenant:create globex --name=Globex --hostname=globex.example.com
```

The check sees caches, disks, jobs and broadcasts through their fakes, so the test registers all four, as in `tests/Feature/Modules/Orders/OrderLeakTests.cs`:

```csharp
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Testing;
using MyApp.Tests.Support.Http;
using Xunit;

namespace MyApp.Tests.Feature.Modules.Orders;

public sealed class OrderLeakTests
{
    [Fact]
    public async Task OrdersStayInTheirTenant()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = static services =>
            {
                CacheFake.Register(services);
                FilesystemFake.Register(services);
                QueueFake.Register(services);
                BroadcastFake.Register(services);
            },
        });
        var client = await app.StartTestClientAsync(TestApi.Cancellation);

        await TenantLeak.AssertNoneAsync(
            client,
            "acme",
            "globex",
            static async tenant => (await tenant.GetJsonAsync("/orders/show-order/" + Guid.NewGuid(), TestApi.Cancellation)).AssertOk(),
            cancellationToken: TestApi.Cancellation);
    }
}
```

A failure names the store, the key or table, and both tenants:

```text
Data crossed between tenant 'acme' and tenant 'globex':
- database table 'orders' of tenant 'acme' changed while only tenant 'globex' worked
- cache key 'latest' has no tenant: tenant 'acme' wrote it and tenant 'globex' wrote it
```

An action with a second parameter also gets a `TenantProbe`.
Store its `Marker`, for example as the name of an order.
The check then also looks for the marker of the first tenant in the rows, responses, cache values, files, jobs and broadcasts of the second one.
Pass `allowed: ["latest"]` for a key or table that both tenants share on purpose.
The check fails when the test proves nothing about a tenant:

- Every request of the tenant fails.
- No request gets a 2xx response, and the tenant uses no cache, disk, queue or broadcast.
  An empty action, an action that uses the client of the test instead of its own, and an action that only gets redirects do this.

The check does not see:

- The tables of the central database.
  The marker still finds a central value that the second tenant reads back.
- Redis, `IAtomicStore`, static fields and external services, unless a marker comes back through a response or a store that it checks.
- Mail and notifications.
- The text inside encrypted values.
- Work that continues after the action ends.
- The work of queued jobs, because `QueueFake` does not run them.
  `QueueFake.Except(typeof(MyJob))` runs that job.

## File URLs

This section describes links to the hostnames of tenants.
With `TENANCY_SHARED_HOSTS`, [links use a shared host](#links-webhooks-and-sockets-on-a-shared-host) unless the request came through a hostname of the tenant, and a tenant needs no hostname.

`TemporaryUrl` and `Url` link to a hostname of the current tenant, and keep the scheme, the port and the path of `FILESYSTEM_URL`.
Inside a request they use the host of that request when it belongs to the current tenant.
In jobs, mail and commands, and for another tenant than the one of the request, they use the first hostname that the tenant received.
`tenant:hostname {code}` shows that hostname first.
A tenant without a hostname gets a `TenancyException` that names the command to add one.

- A link opens on every hostname of its tenant, and on no other tenant.
- `TemporaryUrl` always uses the tenant's hostname, because only your own download route can check its signature.
- `Url` changes only when your application serves the host of `FILESYSTEM_URL`: `localhost`, the host of `APP_URL`, a host in `TENANCY_CENTRAL_HOSTS` or `TENANCY_SHARED_HOSTS`, or a hostname of the current tenant.
  Every other host is a CDN or a public bucket, and stays.
- `DirectTemporaryUrl` returns the URL of an external store unchanged.
- A file that you save without a tenant keeps the host of `FILESYSTEM_URL`.
  Mark its download route with `[CentralRoute]`.

## Links, webhooks and sockets on a shared host

`TENANCY_SHARED_HOSTS` names the hostnames that all tenants share, such as `api.example.com`.
Some requests there carry no token and come from no website of a tenant: a file link in a mail, a webhook, and the socket of a mobile app.
Their address then names the tenant.
On every other hostname nothing in this section applies.

**File links** need no work.
`TemporaryUrl` and `Url` create links to the shared host, unless the current request came through a hostname of the tenant.
A `Url` of a CDN or a public bucket stays as it is.
Links that jobs, mail and commands create use the first host in `TENANCY_SHARED_HOSTS`.
The link contains its tenant, and the signature of `TemporaryUrl` covers it.
A changed or expired link answers 404 before the application reads anything of a tenant.
A link of `Url` has no signature and opens only public files.

**Webhooks and sockets** use a public key, which is random and does not show the name of the tenant.
A tenant has one current key for webhooks and one for sockets, and neither works for the other purpose:

```text
tenant:key acme --create=webhook
tenant:key acme --create=websocket
tenant:key acme
tenant:key acme --replace=webhook --keep-days=30
tenant:key acme --remove=tk_3f0c...
```

The third command shows the keys.
Each command does one action, so it refuses two of `--create`, `--replace` and `--remove` together.
A replaced key works for 7 more days, or for the days in `--keep-days`, so both keys work while you change the other side.
`--keep-days=0` ends it at once.
Other servers notice a removed key after at most `TENANCY_CACHE_SECONDS`.

Put the webhook key in a path segment of its own, anywhere in your route:

```text
[HttpPost("/webhooks/{key}/payments")]
public Task<IActionResult> Paid(string key, CancellationToken cancellationToken)
```

The sender then calls `https://api.example.com/webhooks/tk_3f0c.../payments`, and the action runs inside the tenant.
The key only selects the tenant, and it is not a secret.
Always check the signature of the webhook too, with the secret that this tenant has for the sender.

Give the socket key to Laravel Echo in place of `BROADCAST_WEBSOCKET_KEY`:

```text
new Echo({ broadcaster: 'reverb', key: 'tk_9b1e...', wsHost: 'api.example.com', ... })
```

The route of the WebSocket server must keep `{key}` as a path segment of its own, as the default `/app/{key}` does.
A socket keeps its tenant until it closes, also after you remove its key.
A socket whose address, page or header finds no tenant, or two different ones, closes with code `4001`, and the official client does not try again.
When the central database does not answer, the server refuses the connection, and the client tries again.
Channel authorization is a normal request, which must name the same tenant through its token.

A paused or closed tenant answers as on its own hostname.
Other requests get these answers:

- 404 for a broken link, and for a key that is unknown, removed, expired or made for the other purpose.
  An access token, a page or a header that names a tenant does not change this.
- 404 for an address with more than one key.
- 400 when the address and another source name two different tenants.
- 400 with the code `tenant_required` when nothing names a tenant.

A path segment is a key only when it is `tk_` and 40 lowercase hexadecimal digits.
A path is a file link only when `~iso` follows the path of `FILESYSTEM_URL`, or the name of a disk after it.
Every other path belongs to your application.

## What is separate for each tenant

- The database, its migrations and its seeders.
- Cache values and cache locks.
  `cache:clear` clears only the current tenant, or only the central values without a tenant.
- Files, temporary file URLs and signed URLs.
  Each tenant has its own folder on the disk, and `StorageDisk.Url` includes that folder.
- The notifications in `Larasharp.Notifications.Database` and `MemoryNotificationStore`.
  `DatabaseNotificationStore` uses the `IDatabaseConnection` of the current scope, so saves join the tenant's transaction and land in the tenant's database.
  Set `NOTIFICATIONS_MIGRATION_FOLDER=database/tenant/migrations`, then run `migrations:publish` and `tenant:migrate` so every tenant database has the `notifications` table.
  Your own `INotificationStore` must also save through the `IDatabaseConnection` of the current scope.
- Encrypted cookies and values that `IEncrypter` encrypts.
- JWT tokens, and everything that `Larasharp.OAuth` issues and stores.
- Broadcast channels, presence members, whispers, channel signatures and channel encryption keys.
- The runs of a task with `PerTenant()`.
- Rate limits and idempotency keys.
- The locks of unique jobs, `WithoutOverlapping`, job rate limits, schedules and `--isolated` commands.
- The tenant code in log entries.
- The limits for repeated error reports, so an error of one tenant never hides the same error of another.

## What all tenants share

- The central database, the queues, the failed jobs and the batches.
- Maintenance mode, `queue:restart` and `schedule:interrupt`.
- `APP_KEY` and the rest of the configuration, including the mail account.
  The keys for cookies, encrypted values and signed URLs are derived from `APP_KEY` and the tenant.
- The cookie that bypasses maintenance mode, because maintenance mode stops the whole application.
- The JWT secret and the OAuth signing keys.
  The signed claim separates the tokens.
- The Redis channel that connects the WebSocket servers.
  Each message names its tenant, and a server delivers it only there.
- The limits for WebSocket connections and servers.
- Scheduled tasks without `PerTenant()`.
- Everything that you store through Redis, `IAtomicStore` or an `ICacheDriver` directly, and in static or singleton state.
  Add the tenant to such keys yourself, or use `CacheStore`.
