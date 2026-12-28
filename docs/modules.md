# Module layout

Follow Laravel's separation of application code, framework services and replaceable implementations.
Use the same folder names and namespace casing across modules.
Every C# file declares one top-level type with the same name as the file.
The namespace follows the project root and relative folder, including linked application folders.
Create a folder only when it contains code or resources.

## Framework subsystems

- Start each subsystem in `framework/<Subsystem>/`.
  Keep its public entry point, manager and service provider at that root.
  Name providers after the singular subsystem, such as `NotificationServiceProvider`.
  Split optional third-party backend drivers into standalone packages under `framework/<Subsystem>.<Driver>/` with root namespace `Larasharp.Framework.<Subsystem>` and a `<Driver><Subsystem>ServiceProvider` provider so core modules never pull heavy database, cache, cloud, or telemetry SDKs transitively.
  Keep the HTTP kernel and provider together in `Http/Bootstrap/` so routing and validation never depend on host composition.
  Use a provider when the subsystem registers services.
  Do not add empty managers or providers to value-only libraries.
  Name the provider of an optional package with `[assembly: PackageProvider<T>]`, so that applications [register it by themselves](architecture.md#installed-packages).
  The attribute is for packages that extend an application.
  Only `Tenancy.Cells.Router` has a provider for a standalone program, so it has no such attribute, and [that program registers it](cells-router.md#install).
  Otherwise an application that references the router by mistake would turn into a router.
- Put interfaces in `Contracts/`, including interfaces used by drivers, listeners, middleware and transports.
  Use the C# `I` prefix.
  Only interfaces and the plain records and enums in their signatures belong in `Contracts/`.
  This includes records reached through another record and the cases of a base record.
  Keep logic, attributes, static classes and extension methods outside that folder.
  An interface can supply a default implementation so that existing drivers continue to work when a contract grows.
  Put concrete storage, queue, cache and logging backends in `Drivers/`.
  Put concrete delivery backends in `Transports/`, notification renderers in `Channels/` and notification payloads in `Messages/`.
- Keep middleware in `Middleware/`, controllers in `Controllers/` and exception types and renderers in `Exceptions/`.
  Group other related implementations by responsibility, such as `Workers/`, `Locks/`, `Batches/` and `Failures/`.
  Keep each framework SQL file under `framework/<package>/Sql/<driver>/`, including migrations in its `migrations/` subfolder.
  Keep Lua scripts in `Lua/` and generator resources in `Stubs/`.
  Place application SQL files under `database/migrations/<driver>/` and `database/queries/<driver>/`.
- Register bindings in `Register` and perform startup checks in `BootAsync`.
  Resolve the selected implementation through its contract.
  Keep the settings of a subsystem in its own `<Subsystem>Settings` record, which implements [`ISettings<T>`](configuration.md#settings-of-a-package).
  Older subsystems still have theirs in `framework/Configuration/`.
  Keep application choices in `config/`.
  Keep reusable test doubles in `framework/Testing/`.
  Framework code never references the application.

## Writing a package

Package authors use `Foundation.Isolation` to keep services and asynchronous work in their original scope.
Use `Foundation.Drivers.DriverLifecycle` for shared driver initialization and disposal.
A package can use `QueueManager.Jobs` or `JobContext.Jobs` for the current registry, services and isolation scope.
Change settings in `WithConfig` with `settings.Change<T>` before service providers register.

A driver or a separate package can supply SQL for another package.
Embed each query as `<prefix>.<driver>.<name>.sql` and each migration as `<prefix>.<driver>.migrations.<number>_<name>.sql`.
Register the results of `PackageSql.FindAll` as singletons before the host starts.
Use `DatabaseCacheServiceProvider.Package`, `DatabaseQueueServiceProvider.Package` or `TenancyServiceProvider.Package` as the package name.
For example, a queue dialect can register its own assembly in its provider.

```csharp
foreach (var files in PackageSql.FindAll(DatabaseQueueServiceProvider.Package, GetType().Assembly, "Example.Queue.Sql"))
    services.AddSingleton(files);
```

The last registration for each package and driver supplies both queries and migrations.
Include every query the package needs.
See [the external package test](../tests/PackageAuthor/ExamplePackage.cs) for a working driver.

## Application modules

- Application-wide providers belong in `app/Providers/`.
  Put each feature in `app/Modules/<Name>/` with a single `<Name>Module.cs` implementing `IModule`.
  This type is the feature's service provider.
  Do not register the same module through a second provider.
- Put use cases in `Actions/`, controller actions in `Http/Controllers/`, input models in `Http/Requests/` and validators in `Http/Validators/`.
  Use `Events/`, `Listeners/`, `Jobs/`, `Mail/`, `Notifications/`, `Policies/` and `Mcp/` as needed.
  Reuse the framework's contract and implementation folder conventions for module-local extensions.
- Put host commands in `app/Console/Commands/`, host composition in `bootstrap/` and route or schedule registration in `routes/`.
  Map only application controllers with explicit methods and attribute routes.
  The framework maps no endpoints or URL version prefix on its own.
  An optional package can offer endpoints that the application maps with one call, such as `app.MapOAuth()`, or middleware that the application adds, such as `pipeline.UseTenancy()`.
- Mirror feature paths under `tests/Feature/Modules/<Name>/`.
  Group unit and integration tests by subsystem under `tests/Unit/` and `tests/Integration/`.
  Keep test fixtures in `tests/Support/` and structural rules in `tests/Architecture/`.
  The rules for the boundaries between packages are in [`tests/Architecture/Boundaries/README.md`](../tests/Architecture/Boundaries/README.md).
  Update generators, tests and documentation together when changing these conventions.
