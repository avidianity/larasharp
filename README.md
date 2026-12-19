# larasharp

A Laravel-inspired starter for .NET 11 APIs.
Generate a standalone application with one executable, a platform library and an HTTP test project.

This early version includes command dispatch, a health endpoint, strict analyzers and locked dependencies.
Database access, queues and authentication are still outside this initial build.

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
dotnet run --no-build --project tests/Cedar.Tests
dotnet run --no-build --project src/Cedar.Host -- serve --urls http://127.0.0.1:5080
```

Open [the health endpoint](http://127.0.0.1:5080/health) to check the running version.
Use `list` in place of `serve` to see available commands.

## Project layout

- `src/Cedar.Host` starts the HTTP server and handles commands.
- `src/Cedar.Platform` holds reusable application types.
- `tests/Cedar.Tests` starts the server on a temporary loopback port and sends real HTTP requests.
- `lang/en` holds command messages.

The generated application owns its source and builds independently of this checkout.
GitHub's template button copies the repository with the original names.
Use the commands above to rename projects, namespaces and references automatically.

## Verify the template

Run `dotnet run --file tools/CheckTemplate.cs` from this checkout.
It generates Cedar and Harbor in temporary directories, builds both and checks HTTP and command behavior.

## License

[MIT](LICENSE)
