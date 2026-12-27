# Command line

Run `dotnet run --project app -- list` from the solution root.
Pass a namespace to filter commands, such as `list make`, or pass `--json` to emit machine-readable output.
Use `dotnet run --project app -- help make:controller` to show a command signature, aliases, arguments, and options.
Run `dotnet run --project app -- route:list` (with optional `--method`, `--path`, and `--json`) to inspect all registered HTTP routes.

## Commands

Implement `ICommand` or subclass `ConsoleCommand` in a concrete host class and inject dependencies through its public constructor.
The host discovers commands on startup.
A package contributes commands through a provider that implements `ICommandProvider`:

```csharp
public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(InspectCommand)];
```

The conversion from `typeof` to `CommandEntry` also keeps the constructors of the command in a trimmed application.
Use `CommandSignature` for discovery so listing commands never constructs their dependencies.
The console host resolves the selected command in its own service scope.

```csharp
[CommandSignature(
    "app:inspect {item : Item key} {path? : Optional output path} {--v|verbose : Verbose output} {--tag=* : Filter tags} {--limit=10 : Max items}",
    "Inspect an item",
    Aliases = ["inspect"],
    Hidden = false)]
```

Three more flags decide what happens before the command runs:

- `Boots = false` builds the container, but no provider boots, so a missing table or a check in `BootAsync` cannot stop the command.
  A provider that throws in `Register`, for example because it refuses a setting, still stops it.
  Such a command must not use a service that a provider prepares in `BootAsync`.
- `ChecksServers = false` also runs the command when the settings are not safe for several servers.
- `SourceOnly = true` hides the command in a published application, because it writes source files.

Subclass `ConsoleCommand` and override `ExecuteAsync(ConsoleContext context)` to return explicit exit codes (`CommandExitCodes.Success`, `CommandExitCodes.Failure`, or `CommandExitCodes.Invalid`).
Implement `ICommand.HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)` when you only need a zero exit code on completion.
Read a scalar with `arguments.Get("item")`, check a flag with `arguments.Has("verbose")`, and read repeated values with `arguments.All("tag")`.
Use `{users*}` for one or more values and `{users?*}` for zero or more.
Only the final positional argument can repeat.
Declare all required positional arguments before optional or defaulted ones.
Use `{path?}` for an optional trailing argument and `{--limit=}` for an option requiring a value when supplied.
Use `{--limit=10}` to supply a default and `{--Q|queue=default : Queue name}` to declare a single-character option shortcut and description.
Options accept `--tag one`, `--tag=two`, `-Q emails`, and `-Q=emails`.
Use `--` before positional values beginning with a dash.
Raise `InvalidDataException` with a user-facing message for invalid input.
Usage and file errors go to stderr and return 1.
Success returns 0.

## Console output and prompts

`ConsoleContext.Output` provides `Line`, `Info`, `Comment`, `Question`, `Warn`, `Error`, `NewLine`, `Table`, `CreateProgressBar`, and `WithProgressBarAsync`.
`ConsoleContext.Input` provides testable prompts (`Ask`, `Confirm`, `Choice`, and `Secret`) backed by an injectable `TextReader` and `TextWriter`.

## Isolatable commands

Implement `IIsolatableCommand` on a command to register the automatic `--isolated` option.
With process-only locks, `--isolated` fails before the command runs.
Configure a [lock store](jobs.md) shared by every process that runs the command.
Running an isolatable command with `--isolated` or `--isolated=2` acquires an atomic lock from `IAtomicStore` so overlapping runs exit immediately with the configured exit code.

## Programmatic execution and events

Call `CommandRegistry.CallAsync(command, arguments, input)` or inject `ICommandDispatcher` to invoke commands in-process and receive `CommandResult(ExitCode, Output, Error)`.
The provider of `Events` dispatches `CommandStarting` and `CommandFinished` around each command of the application and of a package.
A command with `Boots = false` dispatches neither, because its listeners could need what a provider prepares when the application starts.
Implement `ICommandObserver` to be told about a command without the event dispatcher.
Register the observer in the container, or attach it to a `CommandRegistry` with `UseObserver`.

## Generators

Pass these arguments to the host from the solution root.
Feature generators create a missing module provider automatically and preserve an existing one.
See the [module layout rules](modules.md).

```text
make:provider Payments
make:command ReadTotals
make:middleware RequestTiming
make:seeder Invoice
make:test Checkout
make:test Money --unit
make:module Demo
make:event Demo Changed
make:listener Demo Observe Changed
make:channel Demo Orders
make:job Demo SyncTotals
make:mail Demo InvoiceSent
make:notification Demo PaymentFailed
make:policy Demo Invoice
make:mcp-tool Demo FindInvoice
make:mcp-resource Demo Invoice
make:mcp-prompt Demo SummarizeInvoice
make:controller Demo ReadItem
make:validator Demo CreateItem
config:publish broadcasting
lang:publish
```

Use ASCII PascalCase names with at most 100 letters and digits.
Trailing suffixes such as `Policy`, `Command`, `Seeder`, or `Tests` are stripped automatically so names are never double-suffixed.
The CLI walks up from the working directory to find the directory containing `app/Larasharp.App.csproj`.
These commands create the following files relative to that directory.

```text
app/Providers/PaymentsServiceProvider.cs
app/Console/Commands/ReadTotalsCommand.cs
app/Http/Middleware/RequestTimingMiddleware.cs
database/seeders/InvoiceSeeder.cs
tests/Feature/CheckoutTests.cs
tests/Unit/MoneyTests.cs
app/Modules/Demo/DemoModule.cs
app/Modules/Demo/Events/Changed.cs
app/Modules/Demo/Listeners/Observe.cs
app/Modules/Demo/Channels/OrdersChannel.cs
app/Modules/Demo/Jobs/SyncTotalsJob.cs
app/Modules/Demo/Mail/InvoiceSentMail.cs
app/Modules/Demo/Notifications/PaymentFailedNotification.cs
app/Modules/Demo/Policies/InvoicePolicy.cs
app/Modules/Demo/Mcp/FindInvoiceTool.cs
app/Modules/Demo/Mcp/FindInvoiceInput.cs
app/Modules/Demo/Mcp/FindInvoiceInputValidator.cs
app/Modules/Demo/Mcp/FindInvoiceJson.cs
app/Modules/Demo/Mcp/InvoiceResource.cs
app/Modules/Demo/Mcp/SummarizeInvoicePrompt.cs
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
The `make:mcp-*` generators need the optional `Larasharp.Mcp` package, and their classes must be registered as the [MCP guide](mcp.md) shows.

The generated controller accepts `GET /demo/read-item/{id:guid}`.
The controller declares the route with `[Route]` and `[HttpGet]`.
The generated HTTP tests verify that an empty GUID returns 422 and a nonempty GUID reaches the placeholder action.
Replace the 501 response and update the corresponding test when implementing the action.
