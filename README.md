# larasharp

A Laravel-inspired framework for .NET 11 APIs.
Create an application with the `larasharp` installer or reference `Larasharp.Bootstrap` and the driver packages you need.

Start locally without a database.
Install the driver packages you need and select them in your configuration.
Every scaffolded application comes with strict analyzers, OpenAPI contract checks and a Laravel-style command line for generating modules, controllers and jobs.

See the [upgrade guide](docs/upgrade.md) before upgrading a 0.4.0 application.

## Create an application

Install the .NET 11 SDK version selected in [global.json](global.json).
Install the global `Larasharp.Installer` tool and scaffold a new application from anywhere:

```text
dotnet tool install -g Larasharp.Installer
larasharp new Cedar
cd Cedar
dotnet run --project app -- serve --urls http://127.0.0.1:5080
```

Pass `--database=none`, `--cache=redis`, `--queue=redis`, `--mail=smtp`, `--git`, `--branch=main`, `--force`, or `--no-interaction` to customize the scaffold.
Run `larasharp new --help` to inspect all installer options.

A fresh application exposes no routes.
Follow the [module layout](docs/modules.md) when adding features.
Choose URLs in controller attributes and configure OpenAPI independently in `config/OpenApiConfig.cs`.
An HTTP 404 is expected until you add a controller.
Stop the server before generating your first controller.

```text
dotnet run --project app -- make:controller Demo ReadItem
dotnet run --project app -- contract:generate
dotnet run --project tests
```

The [controller guide](docs/http.md) explains where to put routes, validation and actions.
Use `list` in place of `serve` to see available commands.

The installer generates a private owner-only `.env` with a random signing key.
Keep that file out of Git.
Read the [runtime guide](docs/runtime.md) before enabling external services.

## NuGet packages

Every framework subsystem ships as an independent, open-source MIT NuGet package with symbol packages (`.snupkg`) and SourceLink enabled:

- `Larasharp.Bootstrap` - Web and console hosts for the core modules.
- `Larasharp.Testing` - Test fakes (`CacheFake`, `EventFake`, `FilesystemFake`, `MailFake`, `NotificationFake`, `QueueFake`) and frozen clock helpers.
- `Larasharp.Installer` - Global .NET CLI tool (`larasharp new <name>`).
- Core modules: `Larasharp.Support`, `Larasharp.Foundation`, `Larasharp.Configuration`, `Larasharp.Authentication`, `Larasharp.Authorization`, `Larasharp.Hashing`, `Larasharp.Logging`, `Larasharp.Events`.
- Web modules: `Larasharp.Http`, `Larasharp.Validation`, `Larasharp.Pagination`, `Larasharp.OpenApi`, `Larasharp.Console`.
- Data and infrastructure modules: `Larasharp.Database`, `Larasharp.Cache`, `Larasharp.Filesystem`, `Larasharp.Queue`, `Larasharp.Scheduling`, `Larasharp.Mail`, `Larasharp.Notifications`.
- Optional services: `Larasharp.Authentication.Jwt`, `Larasharp.Telemetry`, `Larasharp.Redis`.
- Optional database drivers: `Larasharp.Database.Postgres`, `Larasharp.Database.Sqlite`.
- Optional storage driver modules: `Larasharp.Cache.Database`, `Larasharp.Cache.Redis`, `Larasharp.Filesystem.Azure`, `Larasharp.Notifications.Database`, `Larasharp.Queue.Database`, `Larasharp.Queue.Redis`.
- Optional broadcasting modules: `Larasharp.Broadcasting.Encryption`, `Larasharp.Broadcasting.Pusher`, `Larasharp.Broadcasting.Redis`.
- Optional password hashing modules: `Larasharp.Hashing.Argon2`, `Larasharp.Hashing.Bcrypt`.
- Optional [OAuth 2.1 authorization server](docs/oauth.md): `Larasharp.OAuth`, which is not part of `Larasharp.Bootstrap`.
- Optional [SQL dialect translator](docs/sql-translation.md): `Larasharp.Database.Translation`, which translates PostgreSQL migrations and query files into other dialects such as SQLite and is not part of `Larasharp.Bootstrap`.
- Optional [tenants with their own databases](docs/tenancy.md): `Larasharp.Tenancy`, which is not part of `Larasharp.Bootstrap`.
- Optional [cells](docs/cells.md): `Larasharp.Tenancy.Cells`, which runs several versions of one application side by side for different tenants and is not part of `Larasharp.Bootstrap`.
  The guide [from one application to two cells](docs/cells-guide.md) leads you to the first deployment.
- Tools for a deployment with cells: `Larasharp.Tenancy.Cells.Router`, a [router](docs/cells-router.md) in front of the cells, and `Larasharp.Tenancy.Cells.Control`, a [command line tool](docs/cells-control.md) for the operator.
  Each one runs in its own project, and an application does not reference them.

## Project layout

See [the architecture guide](docs/architecture.md) for the provider lifecycle and extension points.

Start with `app/Program.cs` for commands and `bootstrap/Application.cs` for HTTP startup.

- `app/Modules` contains application features created by the [generators](docs/cli.md).
- `app/Providers` registers application-specific services and overrides.
- `routes/ApiRoutes.cs` maps attribute-routed controllers.
- `routes/ConsoleRoutes.cs` defines application schedules.
- `config` loads typed settings from `.env`.
- `framework` contains the modular NuGet library packages.
- `installer` contains the `Larasharp.Installer` global CLI tool.
- `database` contains driver-scoped migrations (`database/migrations/<driver>`) and parameterized queries (`database/queries/<driver>`).
- `lang/en` contains messages for HTTP responses, validation and commands.
- `storage` holds runtime files and logs.
- `tests` separates architecture, feature, integration and unit tests from shared test helpers.

## Guides

See the [HTTP pipeline and OpenAPI guide](docs/http.md), [cookies guide](docs/cookies.md), [commands and generators](docs/cli.md), [configuration and logging](docs/core.md), [database access](docs/database.md), [SQL translation](docs/sql-translation.md), [queues and scheduling](docs/jobs.md), [MCP servers](docs/mcp.md) and [drivers](docs/drivers.md).
To report a vulnerability, follow the [security policy](SECURITY.md).
For maintainers, see [delivery checks](docs/delivery.md), [test services](docs/services.md) and [releases](docs/release.md).

## Verify packages and installer locally

Run `lefthook install` once after cloning to enable commit and push checks.
The [delivery guide](docs/delivery.md) lists the required tools.

Run `python3 -B tools/verify_packages.py` from this checkout.
It packs all library packages and `Larasharp.Installer`, verifies package metadata and symbols, installs `larasharp` into a temporary directory, scaffolds `DemoApp`, generates a controller, checks the OpenAPI contract and runs `DemoApp.Tests`.

## License

[MIT](LICENSE)
