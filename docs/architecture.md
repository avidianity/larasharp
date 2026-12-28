# Application and framework architecture

Start in `app/Program.cs` for the command line and `bootstrap/Application.cs` for HTTP.
The application owns its entry points, configuration choices, extensions, schedules and routes.
The framework owns reusable services and their default registrations.
An application cannot access framework internals.

```mermaid
flowchart TD
    Program[app/Program.cs] --> Kernel[ConsoleKernel]
    Kernel --> Registry[Command registry]
    Registry --> Local[Help, generators and setup]
    Registry --> HTTP[bootstrap/Application.cs]
    Registry --> CLI[bootstrap/ConsoleHost.cs]
    HTTP --> Providers[bootstrap/Packages.cs and bootstrap/Providers.cs]
    CLI --> Providers
    Config[config/AppConfig.cs] --> Providers
    Providers --> Framework[Framework providers]
    Framework --> Packages[Providers of the installed packages]
    Packages --> App[Application providers and modules]
    App --> Container[Build one native service container]
    Container --> Pipeline[HttpKernel builds the HTTP pipeline]
    Pipeline --> Controllers[Map controller actions]
    Controllers --> Boot[Boot providers in order]
    Container -->|Console| Boot
    Boot --> Preflight[HTTP preflight]
    Boot --> Worker[Command or worker scope]
    Preflight --> Request[Request scope]
    Request --> Drivers[Named drivers and shared connections]
    Worker --> Drivers
```

## Package dependencies

Use the [package directory](modules.md#package-directory) to check direct dependencies.
Keep references acyclic.
Core packages expose contracts and never select a concrete external driver by referencing its project.
Bootstrap composes core services and loads optional providers from the application.
A driver references its subsystem and the contracts or client library it implements.
Database cache and queue packages depend on Database, leaving the choice of SQL driver to the host.
Cells requires PostgreSQL.
Keep compiler generators separate from runtime references and application code outside framework projects.
Check changes against the [architecture rules](../tests/Architecture/Boundaries/README.md).

## Registering an extension

Run `dotnet run --project app -- make:provider Payments` and rebuild.
The generated `app/Providers/PaymentsServiceProvider.cs` implements `IServiceProviderModule`.
The host discovers application providers and modules in its own assembly.
It registers application providers first, then modules, ordering each group by fully qualified name.
Each module is a provider through `IModule`, so it gets the same registration and boot phases in both hosts.
Modules register dependencies and boot services.
The HTTP kernel maps controller actions independently of module registration.
The registry rejects repeated provider types and closes registration before the host starts.

Use `Register(IServiceCollection)` for service bindings.
Register factories for dependencies whose construction requires other services.
Do not construct a second container or resolve services during registration.
Framework providers run first, so the application can replace the selected bindings.
Override individual keyed drivers by registering the same key in the application.
Queue connection names must be unique.

Use `BootAsync(IServiceProvider, CancellationToken)` for work requiring the complete container.
Use `BootedAsync(IServiceProvider, CancellationToken)` for follow-up hooks after every provider finishes booting, and `StopAsync(IServiceProvider, CancellationToken)` for reverse-order teardown when the host stops.
Register host-level `Booting` and `Booted` callbacks on `ProviderRegistry` before `Attach`.
Their default implementations complete immediately.
The host calls them on each original provider instance before starting the server or running the command.
A failure stops startup.
Use `AmbientTransaction.Suppress()` to run out-of-band work outside an active ambient transaction.
Use a new scope for scoped dependencies during boot.
Let the container dispose services it creates.

## Installed packages

An optional package names its provider with an assembly attribute, and the provider has a constructor without parameters:

```csharp
[assembly: PackageProvider<TenancyServiceProvider>]
```

The class with `[PackageList]` in `bootstrap/Packages.cs` receives the list of these providers when the application compiles.
`bootstrap/Application.cs` passes it to the host with `.WithPackages(Packages.All)`.
The generated list creates package providers directly.
The host also scans the application assembly for providers, commands and seeders.
For Native AOT, the generator preserves constructors of application providers, commands, seeders, jobs, listeners, events, notifications, broadcast channels, policies, controllers and validators.
This includes internal classes and private nested classes.
Declare these classes in the source of the application itself, outside generic and file-local types.
A native build does not keep such classes of a referenced class library, unless that library preserves their constructors.
Discovery cannot construct open generic types.
The generator cannot inspect types emitted by other source generators or preserve arbitrary application payloads for JSON serialization.
Register JSON metadata separately for those payloads.
Preserving a controller constructor does not make MVC actions compatible with Native AOT.

- The providers register in this order: the framework, the installed packages, the application.
- A package comes after every package that it uses.
  Packages that do not use each other are sorted by name.
- To pass arguments to the provider of a package, add it to `bootstrap/Providers.cs`.
  It takes the place of the generated one, at the same position.
- A package reference with `PrivateAssets="all"` in a library, or with `ExcludeAssets="compile"`, hides the package from the compiler of the application.
  Such a package is not in the list, so add its provider to `bootstrap/Providers.cs`.
- An application that references the framework as projects, not as packages, needs the generator as an analyzer:

```xml
<ProjectReference Include="../framework/Foundation.Generators/Larasharp.Foundation.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

## Choosing where code belongs

Follow the [module layout rules](modules.md) for folder names, namespace boundaries and provider ownership.

- Place application dependencies and overrides in `app/Providers`.
- Put modules in `app/Modules` and implement `IModule`.
- Declare routes on classes derived from `Larasharp.Framework.Http.Controllers.Controller` and keep application logic in actions.
- Use `routes/ApiRoutes.cs` for controller mapping and `routes/ConsoleRoutes.cs` for schedules.
- Register application middleware in `bootstrap/Middleware.cs` before caller-specific limits.
- Use `ICommand` and `[CommandSignature]` for commands and the embedded stubs in `framework/Console/Stubs` for generators.
- Use `ICacheDriver`, `IFilesystemDriver` or `IQueueDriver` to add a backend.
- Register an `IIsolationScope` to keep cache, lock, limit, file and cookie keys of separate customers apart, as [`Larasharp.Tenancy`](tenancy.md) does.
- Register a keyed `IMailTransport` or `INotificationTransport` to customize delivery.
- Put shared framework logic and its provider together under `framework/<Subsystem>`.

The root configuration directory belongs to the application.
The framework defines all typed application options in `framework/Configuration`.
The application loads them from the private environment file and applies HTTP settings in `config/AppConfig.cs`.
The sample file supplies defaults only for commands explicitly supporting them.

## Runtime and verification

The HTTP and console hosts share providers and create scopes for requests, commands and jobs.
Help, generators and environment setup run without starting the runtime services.
The contract command builds the HTTP routes without starting the server.
A fresh application has no routes and an empty OpenAPI paths object.
The application controls API documentation through `config/OpenApiConfig.cs`.
The HTTP host registers OpenAPI services only when the application opts in.
The job registry resolves legacy names only for explicitly registered types.

The host shares connection pools, the clock, telemetry and driver instances.
Request logs, stores, dispatchers and queue managers resolve within the current scope.
Do not retain scoped objects after completing a request or job.
The English validation catalog and field naming conventions are shared across hosts in a process.

Startup checks the default disk and required database and Redis connections.
Local disk checks inspect the directory without writing files.
The Azure check verifies that the container exists.
Expose readiness through a controller only if your deployment needs an HTTP probe.

The architecture tests check registration order, overrides, boot failure, dependency direction and extension contracts.
Factory runs the accepted suite, the candidate suite and two independently generated applications.
Its Cedar check generates all seven extension types and exercises the command, listener discovery and controller validation.
Generated feature tests exercise validation and the 501 placeholder over HTTP.
