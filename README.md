# larasharp

A Laravel-inspired starter for .NET 11 APIs.
Generate a standalone application with one executable, a framework library and a test project.

Start locally without a database.
Add PostgreSQL migrations, Redis caching or Azure Blob Storage through configuration.
The template includes strict analyzers, locked dependencies and a command line for generating modules and controllers.

## Create an application

Install the .NET 11 SDK version selected in [global.json](global.json).
Use the same commands on Linux, macOS and Windows.
Run these commands from the directory where you want both the template and your application.

```text
git clone https://github.com/avidianity/larasharp.git
dotnet new install ./larasharp
dotnet new larasharp -n Cedar -o Cedar
cd Cedar
dotnet restore --locked-mode
dotnet build --no-restore
dotnet run --no-build --project tests
dotnet run --no-build --project app -- env:init
dotnet run --no-build --project app -- serve --urls http://127.0.0.1:5080
```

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

The `env:init` command creates a private `.env` with a random signing key.
Keep that file out of Git.
Read the [runtime guide](docs/runtime.md) before enabling external services.

## Project layout

See [the architecture guide](docs/architecture.md) for the provider lifecycle and extension points.

Start with `app/Program.cs` for commands and `bootstrap/Application.cs` for HTTP startup.

- `app/Modules` contains application features created by the [generators](docs/cli.md).
- `app/Providers` registers application-specific services and overrides.
- `routes/ApiRoutes.cs` maps attribute-routed controllers.
- `routes/ConsoleRoutes.cs` defines application schedules.
- `config` loads typed settings from `.env`.
- `framework` contains reusable HTTP, database, storage, queue and console code.
- `database` contains PostgreSQL migrations and parameterized queries.
- `lang/en` contains messages for HTTP responses, validation and commands.
- `storage` holds runtime files and logs.
- `tests` separates feature, integration and unit tests from shared test helpers.

The host references the framework library.
The framework library has no project dependencies.
The test project references the host.

The generated application owns its source and builds independently of this checkout.
GitHub's template button copies the repository with the original names.
Use the commands above to rename projects, namespaces and references automatically.
Choose a name that starts with a letter.
Spaces, hyphens and underscores are removed from project identifiers, so `Harbor-App` becomes `HarborApp`.
Dots preserve namespace segments.

## Guides

See the [HTTP pipeline and OpenAPI guide](docs/http.md), [commands and generators](docs/cli.md), [configuration and logging](docs/core.md), [database access](docs/database.md), [queues and scheduling](docs/jobs.md) and [drivers](docs/drivers.md).
For maintainers, see [delivery checks](docs/delivery.md), [test services](docs/services.md) and [releases](docs/release.md).

## Verify the template

Run `lefthook install` once after cloning to enable commit and push checks.
The [delivery guide](docs/delivery.md) lists the required tools.

Run `dotnet run --file tools/CheckTemplate.cs` from this checkout.
It generates Cedar and Harbor-App in temporary directories, builds both and checks HTTP and command behavior.

## License

[MIT](LICENSE)
