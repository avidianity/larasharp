# Command line

Create one registry at startup and pass the solution root to the generators.
Register each module's handlers before dispatch.

```csharp
var line = CommandLine.Create(ProjectRoot.Find(Directory.GetCurrentDirectory()));
line.Register("inspect {item} {format=text} {--verbose} {--tag=*}", "Inspect an item", Inspect.Handle);
return await line.RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
```

Handlers take `Arguments` and `TextWriter` and return `Task`.
Read a scalar with `Get("item")`, check a flag with `Has("verbose")`, and read repeated values with `All("tag")`.
Use `{path?}` for an optional trailing argument and `{--limit=}` for an option requiring a value when supplied.
Use `{--limit=10}` to supply a default.
Options accept `--tag one` and `--tag=two`.
Use `--` before positional values beginning with a dash.
Raise `InvalidDataException` with a user-facing message for invalid input.
Usage and file errors go to stderr and return 1.
Success returns 0.

## Generators

Pass these arguments to the host from the solution root.

```text
list
help make:endpoint
make:module Demo
make:event Demo Changed
make:listener Demo Observe Changed
make:endpoint Demo ReadItem
```

Use ASCII PascalCase names with at most 100 letters and digits.
The CLI walks up from the working directory to find the directory containing `app/Larasharp.Host.csproj`.
The commands above create these files relative to that directory.

```text
app/Modules/Demo/DemoModule.cs
app/Modules/Demo/Events/Changed.cs
app/Modules/Demo/Listeners/Observe.cs
app/Modules/Demo/Http/V1/ReadItem.cs
app/Modules/Demo/Http/Requests/ReadItemRequest.cs
app/Modules/Demo/Http/Requests/ReadItemValidator.cs
app/Modules/Demo/Actions/ReadItemHandler.cs
tests/Feature/Demo/ReadItemTests.cs
```

Generators reject existing files.
Create the event before compiling its listener.
Implement the generated listener and confirm discovery with `event:list`.
Call `ReadItem.Register(builder.Services)` before building the host.
Call `ReadItem.Map(routes)` from `DemoModule.Map` and call `DemoModule.Map(v1)` inside `ApiRoutes.MapVersioned` in `routes/Http/ApiRoutes.cs`.
The generated endpoint uses the versioned group and validates its route ID with FluentValidation.
Replace the placeholder 501 response and five failing tests before shipping.
