# From one application to two cells

This guide starts with an empty folder and ends with two versions of one application that run side by side.
You run every command on your own computer, with Docker Compose.
It takes about half an hour.

**This guide is for a deployment without tenants.**
If you already have tenants, do not create a cell: no command brings them into one, and they stop working.

## What a cell is

A normal deployment has one version of your application, and all customers use it.
When you deploy a new version, all customers get it at the same moment.

A cell is one complete installation of your application: web processes, workers and a scheduler, all with the same version and the same settings.
You can run several cells next to each other.
Each [tenant](tenancy.md) belongs to exactly one cell, and you can move it to another one.
So you can give a new version to one tenant first, look at the result, and move the others later.
When the new version does not work for that tenant, you bring it back.

You need cells when at least one of these sentences is true:

- A new version must reach a few tenants before all others.
- Some tenants must stay on an older version for a while.
- One broken version, or one tenant with a lot of work, must not hurt all tenants.

You do not need cells for these reasons:

- **More load.** Start [more servers of one application](scaling.md).
- **A deployment without downtime.** Replace the processes of one application [one after the other](scaling.md#replacing-a-release).
- **Separate data.** [Tenants with their own databases](tenancy.md) have it without cells.

Cells cost something: each cell needs its own processes, and you operate two more programs.
The router stands in front of the cells and sends each request to the right one.
The control tool is a command line program that creates cells and moves tenants.

## The parts

```text
client -> router -> cell-a (version 1.0.0): serve, queue:work, schedule:work
                 -> cell-b (version 1.1.0): serve, queue:work, schedule:work

central database: the tenants, the cells and the jobs
one database for each tenant
Redis: cache and locks of all cells
```

- The [router](cells-router.md) receives every request, and sends it to the cell of the tenant.
- The [control tool](cells-control.md) creates cells and tenants, and moves tenants.
  You run it by hand or from a script, and it ends after each command.
- Your application does not know the other cells.

**You start and stop all processes, never the framework.**
The control tool tells you what must run, waits until it runs, and tells you what may stop.
Use the tool that you already have for this, such as Docker Compose, systemd or Kubernetes.
This guide uses Docker Compose.

**Start with cells before your first real tenant.**
As soon as the first cell exists, no process without a cell starts any more, so nobody would serve a tenant without a cell.
`cell:create` therefore refuses the first cell while such tenants exist.

## 1. Create the projects

You need the .NET SDK 11, Docker with Compose, `openssl` and `curl`.
Create an empty folder, and run all commands of this guide in it:

```sh
mkdir shop-deployment
cd shop-deployment
```

Create the application with the [installer](installer.md):

```sh
dotnet tool install -g Larasharp.Installer
larasharp new Shop --no-interaction
```

When Linux does not find `larasharp`, run `export PATH="$PATH:$HOME/.dotnet/tools"` first.

Commands of the application read `Shop/.env`, and refuse the password `change-me` of a new application.
Change the line in `Shop/.env` to any other password.
Nothing connects to a database yet:

```dotenv
DB_PASSWORD=not-used-yet
```

Add the packages for tenants and cells:

```sh
cd Shop
dotnet add app package Larasharp.Tenancy
dotnet add app package Larasharp.Tenancy.Cells
dotnet add app package Larasharp.Queue.Database
dotnet add app package Larasharp.Cache.Redis
dotnet run --project app -- tenant:install
dotnet run --project app -- cell:install
cd ..
```

Both `install` commands only write migrations.
Then call `UseTenancy` in `Shop/bootstrap/Application.cs`, as the [tenancy guide](tenancy.md#install) shows.

The router and the control tool are two small projects next to the application:

```sh
dotnet new web --name Router
dotnet add Router package Larasharp.Tenancy.Cells.Router
dotnet new console --name Control
dotnet add Control package Larasharp.Tenancy.Cells.Control
```

Replace `Router/Program.cs` with the [program of the router](cells-router.md#install).
Replace `Control/Program.cs` with the [program of the control tool](cells-control.md#start).

## 2. Trust the router

A cell sees the router as its client.
Without the next step, all clients together share the rate limit of one address, and get the answer 429 soon.

Let the application read the real address from the headers of the router.
Later, the containers use the network `10.90.0.0/24`, so trust this network in `Shop/app/Providers/AppServiceProvider.cs`:

```csharp
using Larasharp.Framework.Http;
using Microsoft.AspNetCore.HttpOverrides;

public void Register(IServiceCollection services)
{
    services.Configure<HttpOptions>(static options => options.ForwardedHeaders = static forwarded =>
    {
        forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("10.90.0.0/24"));
    });
}
```

Only the router may reach the cells, because everybody in this network can now choose the address of a client.

## 3. Add a feature

A list of notes is enough to see in which database a request arrives.
Create the table with a migration for the databases of the tenants:

```sh
cat > "Shop/database/tenant/migrations/pgsql/$(date -u +%Y%m%d%H%M%S)_create_notes.sql" <<'SQL'
-- +migrate Up
create table notes (
    id bigint generated always as identity primary key,
    body text not null
);
create trigger capture after insert or update or delete on notes
    for each row execute function history.capture();

-- +migrate Down
drop table notes;
SQL
```

The name starts with the current time in UTC, so it sorts after the migrations that are already in this folder.
A new application records every change of a table, so each table needs the trigger, and each write needs [a session context](database.md).

A request for a new note needs a text.
Describe it in `Shop/app/Modules/Notes/Http/Requests/CreateNoteRequest.cs`:

```csharp
namespace Shop.App.Modules.Notes.Http.Requests;

internal sealed class CreateNoteRequest
{
    public string Body { get; init; } = "";
}
```

[Validate](validation.md) it in `Shop/app/Modules/Notes/Http/Validators/CreateNoteValidator.cs`:

```csharp
using Larasharp.Framework.Validation;
using Shop.App.Modules.Notes.Http.Requests;

namespace Shop.App.Modules.Notes.Http.Validators;

internal sealed class CreateNoteValidator : Validator<CreateNoteRequest>
{
    protected override void Rules(RuleBuilder<CreateNoteRequest> rules) =>
        rules.Field(request => request.Body, "required|max:1000");
}
```

Create the controller in `Shop/app/Modules/Notes/Http/Controllers/NotesController.cs`:

```csharp
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Microsoft.AspNetCore.Mvc;
using Shop.App.Modules.Notes.Http.Requests;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace Shop.App.Modules.Notes.Http.Controllers;

[Route("notes")]
internal sealed class NotesController(IDatabaseConnection database) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        Ok(await database.ScalarAsync<string[]>($"select coalesce(array_agg(body order by id), '{{}}') from notes", cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Store([FromQuery] CreateNoteRequest request, CancellationToken cancellationToken)
    {
        await database.WithContextAsync(new DatabaseSessionContext("guest", HttpContext.TraceIdentifier), db =>
            db.ExecuteAsync($"insert into notes (body) values ({request.Body})", cancellationToken), cancellationToken);
        return NoContent();
    }
}
```

The code contains nothing about tenants or cells.

## 4. Build the images

Write this `Dockerfile`:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /source
COPY . .
ARG VERSION=1.0.0
RUN dotnet publish Shop/app -c Release -o /out/shop -p:Version=$VERSION
RUN dotnet publish Router -c Release -o /out/router
RUN dotnet publish Control -c Release -o /out/control

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
WORKDIR /app
RUN mkdir storage && chown app storage
USER app

FROM base AS shop
COPY --from=build /out/shop ./
ENTRYPOINT ["dotnet", "Shop.Host.dll"]

FROM base AS router
COPY --from=build /out/router ./
ENTRYPOINT ["dotnet", "Router.dll"]

FROM base AS control
COPY --from=build /out/control ./
ENTRYPOINT ["dotnet", "Control.dll"]
```

Write this `.dockerignore`, so no image contains a password:

```text
**/bin
**/obj
**/.env
**/.git
compose.yaml
Dockerfile
descriptions
```

The version of a cell is the version of its assembly, so `-p:Version` sets it.
Build all three images:

```sh
docker build --target shop --tag shop:1.0.0 .
docker build --target router --tag shop-router:1.0.0 .
docker build --target control --tag shop-control:1.0.0 .
```

## 5. Describe the deployment

Create the passwords and keys.
The two logins stay empty, because the control tool chooses their names:

```sh
(
  umask 077
  {
    for name in POSTGRES CONTROL ROUTER CELL_A CELL_B; do
      echo "${name}_PASSWORD=$(openssl rand -hex 24)"
    done
    echo "APP_KEY=base64:$(openssl rand -base64 32)"
    echo "JWT_SECRET=$(openssl rand -hex 32)"
    echo "FILESYSTEM_KEY=$(openssl rand -hex 32)"
    echo "CELL_A_LOGIN="
    echo "CELL_B_LOGIN="
  } > .env
)
mkdir descriptions
```

Write this `compose.yaml`:

```yaml
x-shop: &shop
  image: shop:${SHOP_VERSION:-1.0.0}
  restart: unless-stopped
  env_file: Shop/.env.example
  volumes: ["files:/app/storage"]
  stop_grace_period: 60s
  depends_on: [postgres, redis]

x-settings: &settings
  APP_ENV: production
  APP_KEY: ${APP_KEY}
  APP_MULTI_SERVER: "true"
  MAINTENANCE_DRIVER: cache
  JWT_SECRET: ${JWT_SECRET}
  DB_CONNECTION: pgsql
  DB_HOST: postgres
  DB_SSLMODE: disable
  QUEUE_CONNECTION: database
  CACHE_STORE: redis
  REDIS_CONNECTION: redis:6379
  FILESYSTEM_SHARED: "true"
  FILESYSTEM_KEY: ${FILESYSTEM_KEY}
  LOG_CHANNEL: stderr

x-cell-a: &cell-a
  <<: *settings
  APP_INSTANCE: cell-a
  DB_USERNAME: ${CELL_A_LOGIN}
  DB_PASSWORD: ${CELL_A_PASSWORD}
  TENANCY_DB_USERNAME: ${CELL_A_LOGIN}
  TENANCY_DB_PASSWORD: ${CELL_A_PASSWORD}

x-cell-b: &cell-b
  <<: *settings
  APP_INSTANCE: cell-b
  DB_USERNAME: ${CELL_B_LOGIN}
  DB_PASSWORD: ${CELL_B_PASSWORD}
  TENANCY_DB_USERNAME: ${CELL_B_LOGIN}
  TENANCY_DB_PASSWORD: ${CELL_B_PASSWORD}

services:
  postgres:
    image: postgres:19
    environment:
      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD}
    volumes: ["databases:/var/lib/postgresql"]
    healthcheck:
      test: pg_isready --username=postgres --host=127.0.0.1
      interval: 1s
      retries: 60

  redis:
    image: redis:8

  # Runs commands of the application with the login that owns the central tables.
  owner:
    <<: *shop
    restart: "no"
    profiles: [tools]
    environment:
      <<: *settings
      DB_USERNAME: control
      DB_PASSWORD: ${CONTROL_PASSWORD}

  control:
    image: shop-control:1.0.0
    profiles: [tools]
    volumes: ["./descriptions:/descriptions:ro"]
    environment:
      DB_CONNECTION: pgsql
      DB_HOST: postgres
      DB_PORT: "5432"
      DB_DATABASE: shop
      DB_USERNAME: control
      DB_PASSWORD: ${CONTROL_PASSWORD}
      DB_SSLMODE: disable
      CONTROL_CELL_CELL_A_PASSWORD: ${CELL_A_PASSWORD}
      CONTROL_CELL_CELL_B_PASSWORD: ${CELL_B_PASSWORD}

  router:
    image: shop-router:1.0.0
    restart: unless-stopped
    profiles: [router]
    command: [--urls, "http://0.0.0.0:8080"]
    ports: ["127.0.0.1:8080:8080"]
    stop_grace_period: 45s
    environment:
      DB_CONNECTION: pgsql
      DB_HOST: postgres
      DB_PORT: "5432"
      DB_DATABASE: shop
      DB_USERNAME: router
      DB_PASSWORD: ${ROUTER_PASSWORD}
      DB_SSLMODE: disable

  cell-a-web:
    <<: *shop
    image: shop:1.0.0
    profiles: [cell-a]
    environment: *cell-a
    command: [serve, --urls, "http://0.0.0.0:8080"]
  cell-a-queue:
    <<: *shop
    image: shop:1.0.0
    profiles: [cell-a]
    environment: *cell-a
    command: ["queue:work", "--tries=3"]
  cell-a-schedule:
    <<: *shop
    image: shop:1.0.0
    profiles: [cell-a]
    environment: *cell-a
    command: ["schedule:work"]

  cell-b-web:
    <<: *shop
    image: shop:1.1.0
    profiles: [cell-b]
    environment: *cell-b
    command: [serve, --urls, "http://0.0.0.0:8080"]
  cell-b-queue:
    <<: *shop
    image: shop:1.1.0
    profiles: [cell-b]
    environment: *cell-b
    command: ["queue:work", "--tries=3"]
  cell-b-schedule:
    <<: *shop
    image: shop:1.1.0
    profiles: [cell-b]
    environment: *cell-b
    command: ["schedule:work"]

networks:
  default:
    ipam:
      config: [{ subnet: 10.90.0.0/24 }]

volumes:
  databases:
  files:
```

- `Shop/.env.example` gives every setting its default, and `environment` wins over it.
  An application does not start when one of these settings is missing, and prints only its name.
- [All cells](cells.md#configuration) have the same keys, the same Redis server and the same files.
- `--tries=3` lets another worker repeat a job when its worker was killed.
  With the default of one attempt, the job fails instead.
- The profiles keep a cell off until you start it.
- `DB_SSLMODE: disable` and the open port without TLS are only for this example on one computer.

## 6. Create the central database

Start PostgreSQL and Redis, and create the login of the control tool:

```sh
docker compose up --detach --wait postgres redis
. ./.env
docker compose exec -T postgres psql --username=postgres <<SQL
create role control login createdb createrole password '$CONTROL_PASSWORD';
create database shop owner control;
SQL
```

Create the central tables:

```sh
docker compose run --rm owner migrate
```

Only this login may change the central tables.
The cells get logins that cannot.

## 7. Create the first cell

The control tool must know the version, the migrations and the jobs of the application.
The application prints them, without any key:

```sh
docker compose run --rm -T owner cell:describe > descriptions/shop-1.0.0.json
```

Create the cell:

```sh
docker compose run --rm control cell:create cell-a --url=http://cell-a-web:8080 --description=/descriptions/shop-1.0.0.json
```

The command creates a login, and then waits up to 5 minutes for you:

```text
  add cell 'cell-a'
  create login 'cell_a_af863b88d78b4351' on the central server
  take the public rights from the tenant databases on the central server
  give login 'cell_a_af863b88d78b4351' its rights on the central tables
  wait for the processes of cell 'cell-a'
  Start serve, queue, schedule of version 1.0.0 with APP_INSTANCE=cell-a, DB_USERNAME=cell_a_af863b88d78b4351 and TENANCY_DB_USERNAME=cell_a_af863b88d78b4351.
  The password of both logins is the one that you gave the control tool. The login has no rights on the tables of your application yet.
```

Let it wait.
Open a second terminal in the same folder, and write the login from your output into `.env`:

```dotenv
CELL_A_LOGIN=cell_a_af863b88d78b4351
```

Then start the processes there:

```sh
docker compose --profile cell-a up --detach
```

A few seconds later, the first terminal ends with this line:

```text
[INFO] cell.create 01a2b46a-1f3c-7a55-af86-3b88d78b4351 is done.
```

When the 5 minutes were not enough, start the processes and repeat the same `cell:create` command.

The login of the cell has no rights on central tables of your own.
This application has none.
Otherwise [grant them](cells.md#database-rights) before you start the processes.

## 8. Start the router

The router needs its own login, which can only read routes.
Create it with the [rights of the router](cells-router.md#database-rights):

```sh
. ./.env
docker compose exec -T postgres psql --username=postgres --dbname=shop <<SQL
create role router login password '$ROUTER_PASSWORD';
grant usage on schema framework to router;
grant select (id, name, version_line, api_url, status) on framework.cells to router;
grant select (id, revision) on framework.cell_routing to router;
grant select (id, cell_id, code, status) on framework.tenants to router;
grant select (tenant_id, hostname) on framework.tenant_hostnames to router;
grant select (tenant_id, key, expires_at) on framework.tenant_keys to router;
grant select, insert, update, delete on framework.cell_instances to router;
SQL
docker compose --profile router up --detach
```

Ask it whether it is ready:

```sh
curl --include http://localhost:8080/health/ready
```

It answers `200` after about a second.

## 9. Create a tenant

A tenant needs two commands, because the control tool may create databases, and only the cell knows its migrations.
First create the database:

```sh
docker compose run --rm control tenant:create acme --cell=cell-a --name="Acme Inc" --hostname=acme.example.com
```

The control tool prints the second command.
Run it in the cell:

```sh
docker compose exec cell-a-web dotnet Shop.Host.dll tenant:create acme --hostname=acme.example.com
```

It ends with this line:

```text
[INFO] Tenant 'acme' is active.
```

Write and read a note.
`acme.example.com` does not lead to your computer, so `curl` sends the name itself:

```sh
curl --include --request POST --header 'Host: acme.example.com' 'http://localhost:8080/notes?body=hello'
curl --include --header 'Host: acme.example.com' http://localhost:8080/notes
```

```text
HTTP/1.1 200 OK
Larasharp-Version: 1.0.0

["hello"]
```

The router reads the routes once a second.
So a new tenant can get `404 This address is unknown.` for a moment.

You now have one complete cell.
The rest of this guide adds the second one.

## 10. Create the second cell

Change the application, so there is a new version.
Add a second migration:

```sh
cat > "Shop/database/tenant/migrations/pgsql/$(date -u +%Y%m%d%H%M%S)_add_pinned_to_notes.sql" <<'SQL'
-- +migrate Up
alter table notes add column pinned boolean not null default false;

-- +migrate Down
alter table notes drop column pinned;
SQL
```

Add new migrations, and never change old ones.
A tenant can only move to a version whose first migrations are the ones that already ran for it.

Build version 1.1.0, run its central migrations, and let it describe itself:

```sh
docker build --target shop --tag shop:1.1.0 --build-arg VERSION=1.1.0 .
SHOP_VERSION=1.1.0 docker compose run --rm owner migrate
SHOP_VERSION=1.1.0 docker compose run --rm -T owner cell:describe > descriptions/shop-1.1.0.json
```

Both versions use the same central tables, so a central migration must also [work with the old version](cells-control.md#safe-migrations).

Create the cell as before:

```sh
docker compose run --rm control cell:create cell-b --url=http://cell-b-web:8080 --description=/descriptions/shop-1.1.0.json
```

While it waits, write the printed login into `.env` as `CELL_B_LOGIN`, and start the processes in the second terminal:

```sh
docker compose --profile cell-b up --detach
```

Look at both cells:

```sh
docker compose run --rm control cell:list
```

`cell-a` has one tenant, and `cell-b` has none.
Version 1.0.0 still serves `acme`, and nothing changed for it.

## 11. Move the tenant

A move closes the old database and opens the new one, so the control tool must act for the logins of both cells.
Allow it once for each new cell:

```sh
. ./.env
docker compose exec -T postgres psql --username=postgres <<SQL
grant $CELL_A_LOGIN, $CELL_B_LOGIN to control with admin true, inherit true, set true;
SQL
```

Start the move:

```sh
docker compose run --rm control tenant:move acme --to=cell-b
```

The tool closes the tenant, copies its database, and then waits for the migrations of the new version:

```text
  The database has 7.9 MB, and server 'postgres:5432' needs this much free space.
  close tenant 'acme' for move 01a2b46a-6812-7154-88e4-c548e75eac21
  wait until the cell that serves tenant 'acme' has no work for it
  close database 'acme_3853aefdacbf41a3abf1b72b296862e5'
  copy it to database 'acme_01a2b46a6812715488e4c548e75eac21'
  compare both databases
  prepare the copy for cell 'cell-b'
  Run this command in cell 'cell-b' now. The move goes on when all its migrations ran:
    cell:prepare 01a2b46a-6812-7154-88e4-c548e75eac21
```

Run the printed command in the second terminal, with the ID from your output:

```sh
docker compose exec cell-b-web dotnet Shop.Host.dll cell:prepare 01a2b46a-6812-7154-88e4-c548e75eac21
```

The move then finishes by itself:

```text
  give tenant 'acme' to cell 'cell-b'
  open database 'acme_01a2b46a6812715488e4c548e75eac21' for cell 'cell-b'
  wait until cell 'cell-b' and the routers know the tenant
  open tenant 'acme' in cell 'cell-b'
  The old database 'acme_3853aefdacbf41a3abf1b72b296862e5' stays. After 7 days, 'tenant:drop-copy acme' deletes it.
```

Read the note again:

```sh
curl --include --header 'Host: acme.example.com' http://localhost:8080/notes
```

```text
HTTP/1.1 200 OK
Larasharp-Version: 1.1.0

["hello"]
```

The address and the data are the same, and another version answers.

During the move, the tenant answers `503` with `Retry-After`, and its jobs wait.
A small database needs a few seconds, and also the time until you run `cell:prepare`.
So a script should start that command as soon as the tool prints it.
Other tenants notice nothing.

## 12. Look around

Let the control tool look for problems:

```sh
docker compose run --rm control server:check
```

It names the old copy of the database, and ends with exit code `1`.
This is right as long as you keep the copy for the way back.

Bring the tenant back when the new version does not work for it.
**This deletes every change of the tenant since the move**, for example new notes and changed passwords.
Read first [what else it does](cells-control.md#bring-a-tenant-back):

```sh
docker compose run --rm control tenant:move acme --back --discard-changes
```

The way back ends when `cell-a` drains or retires, and when you delete the old copy.
So keep `cell-a` active as long as you may need it.

Stop the processes of one cell by their names:

```sh
docker compose stop cell-a-web cell-a-queue cell-a-schedule
```

The tenants of this cell get the answer `502` until you start it again.
Do not use `docker compose --profile cell-a stop`, because it also stops PostgreSQL and Redis, which all cells need.
To end a cell for good, follow [Remove a cell](cells-control.md#remove-a-cell).

Delete the whole example with its databases:

```sh
docker compose --profile '*' down --volumes
```

## Before you go live

- [Put a TLS proxy in front](cells-router.md#tls-proxy), and run [at least two routers](cells-router.md#several-routers).
- [Update a cell](cells-control.md#deploy-a-new-version) from 1.1.0 to 1.1.1 without closing a tenant.
  New processes start beside the old ones, and `cell:switch` sends the requests to them.
- Give each process a stop period longer than its longest request or job.
  A move waits up to 5 minutes for a process that was killed, because it could still be working.
- The central database and Redis serve all cells.
  When the central database does not answer, all tenants get errors: `500` in the first 15 seconds, and `503` after that.
  The cells continue by themselves when it is back.
  A scheduled task that was due in the meantime is not repeated, so run an important one by hand.
- [A cell can have its own PostgreSQL server](cells-control.md#settings) for the databases of its tenants.
- Make backups of the central database and of the tenant databases.
- Watch the deployment.
  Let your monitoring ask each router for `/health/ready`, collect the logs of all processes, and run [`server:check`](cells-control.md#check-the-deployment) regularly.
  Its exit code is `1` when it finds a problem.
- All processes of all cells need the same files.
  Here they share the volume `files` of one computer.
  With several machines, use [a shared network file system or Azure storage](scaling.md#recommended-configuration).
- Redis has no password here, and everybody in its network can read and change the cache.
  Set a password in Redis and in `REDIS_CONNECTION`, and let only the cells reach it.
