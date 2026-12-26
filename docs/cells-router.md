# Cells: the router

`Larasharp.Tenancy.Cells.Router` is a process in front of the [cells](cells.md).
It sends each request to the cell that serves the tenant of the request.
Clients use one address, and do not notice in which cell a tenant is.

The router runs in its own small project, and an application must not reference the package.
It reads the central database, but it keeps nothing itself.
So you can run several routers, on one machine or on many.

```text
client -> TLS proxy -> router -> cell-a (version 1.4)
                              -> cell-b (version 1.5)
```

## Install

Create a project next to your application, and add the package:

```sh
dotnet new web --name Router
dotnet add Router package Larasharp.Tenancy.Cells.Router
```

Replace `Router/Program.cs` with this program:

```csharp
using Larasharp.Framework.Tenancy;

var builder = WebApplication.CreateSlimBuilder(args);
new CellsRouterTenancyServiceProvider().Register(builder.Services);
var app = builder.Build();
app.MapCellRouter();
await app.RunAsync();
```

Then write the [settings](#settings), and start it:

```sh
cd Router
dotnet run --urls http://0.0.0.0:8080
```

The central database must have the tables of [`cell:install`](cells.md#install).
Each cell must have its address in the column `framework.cells.api_url`, for example `http://10.0.0.5:5000`.
The [control tool](cells-control.md) writes this address when it creates a cell.
Only the routers may reach the cells over the network, because a cell trusts the headers that a router sends.

`MapCellRouter` takes every request that no other endpoint of the program takes.

## Settings

The router reads environment variables, and then the file `.env` in the folder where it starts.
A variable of the environment wins.
Only the user of the router may read the file, because it contains a password.

```env
DB_CONNECTION=pgsql
DB_HOST=10.0.0.2
DB_PORT=5432
DB_DATABASE=central
DB_USERNAME=router
DB_PASSWORD=change-me
DB_SSLMODE=require

TENANCY_CENTRAL_HOSTS=admin.example.com
TENANCY_SHARED_HOSTS=api.example.com
TENANCY_HEADER=X-Customer
FILESYSTEM_URL=https://api.example.com/files/

ROUTER_TLS_PROXIES=10.0.0.10,10.0.1.0/24
ROUTER_STOP_DELAY_SECONDS=5
ROUTER_STOP_LIMIT_SECONDS=30
```

- `DB_*` is the login for the central database, which must be PostgreSQL.
  Give the router [its own login](#database-rights).
- `TENANCY_CENTRAL_HOSTS`, `TENANCY_SHARED_HOSTS`, `TENANCY_HEADER` and `FILESYSTEM_URL` must have the same values as in the cells.
  With other values, the router and the cell can find different tenants, and the cell then answers 503.
  `FILESYSTEM_URL` is required only with shared hosts.
- `ROUTER_TLS_PROXIES` lists the addresses or networks of your [TLS proxy](#tls-proxy).
  It is empty by default.
- `ROUTER_STOP_DELAY_SECONDS` is how long the router still accepts requests after the signal to stop.
  The default is 5.
- `ROUTER_STOP_LIMIT_SECONDS` is how long open requests may take after that.
  The default is 30.

A missing or wrong setting stops the start, and the message names it.
A change needs a restart.

## Database rights

Create a login for the routers as an administrator, with your own password:

```sql
create role router login password 'change-me';
```

These are all rights that it needs in the central database:

```sql
grant usage on schema framework to router;
grant select (id, name, version_line, api_url, status) on framework.cells to router;
grant select (id, revision) on framework.cell_routing to router;
grant select (id, cell_id, code, status) on framework.tenants to router;
grant select (tenant_id, hostname) on framework.tenant_hostnames to router;
grant select (tenant_id, key, expires_at) on framework.tenant_keys to router;
grant select, insert, update, delete on framework.cell_instances to router;
```

With these rights, the login of a router cannot read the names or the logins of tenant databases.
The router writes only its own row in `framework.cell_instances`, and removes rows that lost routers left there.
Each router uses one connection.

## How the router finds the cell

The router uses the same rules as [the application](tenancy.md#one-address-for-all-tenants):

1. A request to a central host names no tenant.
2. On the hostname of a tenant, that hostname decides.
3. On a shared host, these places can name the tenant: the access token, the page that sends the request (`Origin`), the header `TENANCY_HEADER`, a file link, and a webhook or socket key in the path.
4. Without shared hosts, the header `TENANCY_HEADER` can name the tenant on every host except a central one.

When two places name different tenants, the router answers 400.
It also answers 400 when `Origin`, `Authorization` or `TENANCY_HEADER` comes more than once on a shared host.

The router checks no signature, and it trusts none of these values.
It uses them only to choose a cell.
The cell checks everything again, and refuses a tenant that is not its own.
So a forged token alone reaches a cell, and gets the same 401 there as without a router.

One case differs from a cell without a router.
The router cannot see that a token is expired or forged, so the token still counts as a place that names a tenant.
When such a token names tenant A, and the `Origin` or another place names tenant B, the router answers 400.
A cell alone would ignore an invalid token, and answer as tenant B.
A client with an old token of A therefore gets 400 for every request to B, also for public pages, until it removes the token.
Let a client delete its token when the user changes the tenant, and also when it gets 400 with a token that it kept.

A request without a tenant goes to the default cell.
This is the active cell with the newest version line, and the first name if there are several.
A tenant that no cell serves yet also goes there, and the cell refuses it.

An application with its own `ITenantResolver` can find tenants in places that the router does not know.
Such requests reach the default cell, so do not use such a resolver together with cells.

## What the router passes on

The router changes neither the `Host` header, nor the path, the query, the bodies or the answer.
Uploads, downloads, server-sent events, WebSocket connections and [MCP](mcp.md) work through it.
The router removes the headers that `Connection` names, because they are only for the next server.
The web server hides these names when `Connection` also contains `keep-alive` or `close`, and then the headers reach the cell.

- The router waits 2 seconds for a connection to a cell.
- It ends a request when no byte moves in either direction for 15 minutes.
- It never sends a request twice, even when a cell closes the connection without an answer.
  Only the client knows whether it can send the request again.
- It uses HTTP/1.1 to the cells, so gRPC does not work.

The limits for uploads are divided like this:

- The cell decides how large a body may be, and how slowly a client may send it.
  By default, a cell ends a body that comes slower than 240 bytes per second after the first 5 seconds.
  When the client sends the next piece after that, it gets 408 or 502, and the router closes the connection.
- The router limits only the time without any byte, which is the 15 minutes above.
  So a client that stops in the middle of a body holds one connection of the router for up to 15 minutes, also when the cell has already ended the request.
  A client that keeps sending slowly can hold it for longer only when the cell has no limit for slow bodies.
- The router gives a client 30 seconds to send the headers of a request.
- Neither the router nor a cell limits the number of connections, so let the TLS proxy limit them for each client.

## TLS proxy

The router speaks plain HTTP.
Put a proxy or load balancer with your certificates in front of it.

The proxy must do three things:

1. Keep the original `Host` header.
2. Set `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` itself, and remove every other `X-Forwarded-*` header and `Forwarded` when a client sends them.
   The router trusts all of these headers when they come from the proxy, so a header that the proxy forgets is a header that the client can choose.
3. Pass WebSocket connections on, and not collect answers before it sends them.

For example, with nginx:

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    '' '';
}

upstream routers {
    server 10.0.0.20:8080;
    server 10.0.0.21:8080;
}

server {
    listen 443 ssl;
    server_name .example.com;

    location / {
        proxy_pass http://routers;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto https;
        proxy_set_header X-Forwarded-Host $host;
        proxy_set_header X-Forwarded-Port "";
        proxy_set_header X-Forwarded-Prefix "";
        proxy_set_header Forwarded "";
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_buffering off;
        proxy_request_buffering off;
        proxy_read_timeout 15m;
        proxy_next_upstream off;
        client_max_body_size 0;
    }
}
```

An empty value removes a header in nginx.
nginx cannot remove all headers with one prefix, so add a line for each other `X-Forwarded-*` header that your application reads.
`proxy_next_upstream off` keeps the promise that no request is sent twice.

List the addresses of the proxy in `ROUTER_TLS_PROXIES`.
The router then passes the `X-Forwarded-*` headers of the proxy on as they are.
For every other sender, it removes all `X-Forwarded-*` headers and `Forwarded`, and writes its own from the connection.
Without this setting, each cell sees the address of the proxy as the client, and `http` as the scheme.

A cell reads these headers only when it trusts the router.
Allow this in a service provider of the application, with the addresses of your routers:

```csharp
services.Configure<HttpOptions>(static options => options.ForwardedHeaders = static forwarded =>
{
    forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    forwarded.KnownProxies.Add(IPAddress.Parse("10.0.0.20"));
    forwarded.KnownProxies.Add(IPAddress.Parse("10.0.0.21"));
});
```

If you use `TENANCY_HEADER` without shared hosts, let the proxy remove this header from requests of clients that must not choose a tenant.

## Health checks

| Route | Answer |
| --- | --- |
| `/health/ready` | 200 when the router can send requests to cells, and 503 otherwise |
| `/health/live` | 200 while the process runs |

The router answers these routes only on a host that it does not know, for example its own IP address.
On a central host, a shared host or the hostname of a tenant, the route belongs to the application, and the cell answers.
So let the load balancer ask by address:

```sh
curl -i http://10.0.0.20:8080/health/ready
```

## Several routers

Start the same program with the same settings on each machine, and give all of them to the TLS proxy.
The routers do not know each other, and a client can use another one with each request.

Each router reads all routes once a second.
A change therefore reaches every router after about one second.
The router reports the revision of its routes in `framework.cell_instances` only after it uses them.
A revision is a random value, so two revisions are equal or different, and neither is newer.
The control tool looks at this report when it moves a tenant.

```sql
select host, state, seen_revision, heartbeat_at from framework.cell_instances where role = 'router';
```

A reported revision is a promise only for new requests.
After the report, this router sends no new request by older routes.
A request, a stream or a WebSocket connection that started before can still run in the old cell, and can still write there.
So the reports of all routers do not mean that the old cell has no work of a tenant any more.
The processes of the old cell report their own running work, and a move must wait for them too.

One reading costs time and memory for every tenant.
With 10000 tenants, hostnames and keys, it takes about 0.1 seconds, and the router allocates about 10 to 15 MB each second for it.

A router that was killed cannot remove its row.
The next router that starts removes such old rows.

## When something fails

| Situation | Answer |
| --- | --- |
| The hostname belongs to no tenant | 404 `This address is unknown.` |
| Two places in the request name different tenants | 400 `The request is not valid.` |
| The `Host` header is not valid, for example with port 99999 | 400 `The request is not valid.` |
| The cell does not accept the connection, or closes it without an answer | 502 `The application does not answer.` |
| The tenant moves to another cell at the moment | 503 with `Retry-After`, from the cell |
| No active cell exists for a request without a tenant | 503 with `Retry-After` |
| The router has no routes, or its last report is 15 seconds old | 503 with `Retry-After`, and `/health/ready` fails |

A cell whose `api_url` is not an `http` or `https` address gets no requests, and the log names the address once.
Its tenants get the 503 of the default cell, and all other cells work as before.

The log has a warning with the reason for each 502.
It never contains the address of a request, because the address can contain the signature of a file link or a key.

The answers of the router are plain text, and name neither cells nor tenants.
When the answer of a cell breaks off in the middle, the router closes the connection to the client.

When the central database does not answer, the router uses its last routes for 15 seconds after the last successful report.
The same happens when the router can read, but cannot write its row, because the control tool then believes that it sends no requests.
After that, the routes could be wrong, because a tenant could have moved.
The cells stop to take new work after the same time.
The router tries again every second, and continues by itself.
Its log has one warning when this starts, and one message when it ends.

A router also starts without the central database.
It answers 503 until it has read the routes for the first time.

Do not suspend a machine that runs a router, because its clock stops then.

## Stop and update a router

On `SIGTERM`, the router does this in order:

1. `/health/ready` answers 503, and the row in `framework.cell_instances` says `stopping`.
2. The router accepts requests for `ROUTER_STOP_DELAY_SECONDS`, so the load balancer has time to notice.
3. It closes the WebSocket connections, whose clients then connect again, and accepts no new connection.
4. It waits until the open requests are finished, but at most `ROUTER_STOP_LIMIT_SECONDS`.
5. It removes its row, and ends.

Choose a stop delay that is longer than the time between two health checks of the load balancer, multiplied by the number of failures that it needs.
A long stream, such as server-sent events, uses the whole limit and then breaks off.
Give the process manager more time than both settings together before it kills the process, for example `stop_grace_period: 45s` in Docker Compose.

Update the routers one after the other, so one of them is always ready.
