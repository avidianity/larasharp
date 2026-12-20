# Command line

Run `dotnet run --project app -- list` from the solution root.
Use `dotnet run --project app -- help make:controller` to show a command signature.

## Commands

Implement `ICommand` in a concrete host class and inject dependencies through its public constructor.
The host discovers commands on startup.
Use `CommandSignature` for discovery so listing commands never constructs their dependencies.
The console host resolves the selected command in its own service scope.

```csharp
[CommandSignature("app:inspect {item} {path?} {--verbose} {--tag=*} {--limit=10}", "Inspect an item")]
```

Implement `HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)`.
Read a scalar with `arguments.Get("item")`, check a flag with `arguments.Has("verbose")`, and read repeated values with `arguments.All("tag")`.
Use `{users*}` for one or more values and `{users?*}` for zero or more.
Only the final positional argument can repeat.
Declare all required positional arguments before optional or defaulted ones.
Use `{path?}` for an optional trailing argument and `{--limit=}` for an option requiring a value when supplied.
Use `{--limit=10}` to supply a default.
Options accept `--tag one` and `--tag=two`.
Use `--` before positional values beginning with a dash.
Raise `InvalidDataException` with a user-facing message for invalid input.
Usage and file errors go to stderr and return 1.
Success returns 0.

## Generators

Pass these arguments to the host from the solution root.
Feature generators create a missing module provider automatically and preserve an existing one.
See the [module layout rules](modules.md).

```text
make:provider Payments
make:command ReadTotals
make:module Demo
make:event Demo Changed
make:listener Demo Observe Changed
make:job Demo SyncTotals
make:controller Demo ReadItem
```

Use ASCII PascalCase names with at most 100 letters and digits.
Supply the base name without the generated suffix.
The CLI walks up from the working directory to find the directory containing `app/Larasharp.App.csproj`.
These commands create the following files relative to that directory.

```text
app/Providers/PaymentsServiceProvider.cs
app/Console/Commands/ReadTotalsCommand.cs
app/Modules/Demo/DemoModule.cs
app/Modules/Demo/Events/Changed.cs
app/Modules/Demo/Listeners/Observe.cs
app/Modules/Demo/Jobs/SyncTotalsJob.cs
app/Modules/Demo/Http/Controllers/ReadItemController.cs
app/Modules/Demo/Http/Requests/ReadItemRequest.cs
app/Modules/Demo/Http/Validators/ReadItemValidator.cs
app/Modules/Demo/Actions/ReadItemAction.cs
tests/Feature/Modules/Demo/ReadItemTests.cs
```

Generators render embedded templates from `framework/Console/Stubs` and reject existing files before writing.
Create the event before compiling its listener.
Rebuild the host to discover the generated classes.
Run `app:read-totals` to try the command and `event:list` to check the listener.
Implement the job and listener before dispatching either.
Both placeholders throw to prevent unimplemented work from succeeding silently.

The generated controller accepts `GET /demo/read-item/{id:guid}`.
The controller declares the route with `[Route]` and `[HttpGet]`.
The generated HTTP tests verify that an empty GUID returns 422 and a nonempty GUID reaches the placeholder action.
Replace the 501 response and update the corresponding test when implementing the action.
