# Delivery checks

Install Python 3.11 or newer, Git, the pinned .NET SDK, Lefthook 2.2.2, Gitleaks 8.30.1 and codeint 0.14.0.
Install Docker with Linux containers for integration tests or configure [disposable test services](services.md).
Run `lefthook install` once per clone.
If the SDK lives outside PATH, set `git config --local larasharp.dotnetRoot /absolute/path/to/dotnet-directory`.
Run commands from the repository root.
Use the Python executable on your PATH, such as `python` on Windows.

## C# layout

Give each top-level class, interface, struct, enum, delegate or record its own file.
Match the filename to the declared type, including case.
Keep private implementation details nested when only the owning type uses them.
Use `Type.Part.cs` for partial declarations and leave generated files to their generators.

Start each namespace with the project's `RootNamespace` and append each directory in order.
The application links `bootstrap/`, `config/` and `routes/` as `Bootstrap/`, `Config/` and `Routes/`.
For example, `routes/ApiRoutes.cs` declares `Larasharp.App.Routes`.
A scaffolded Cedar application uses `Cedar.App.Routes` for the same file.

Keep application registration in the host.
Pass application callbacks into framework code when the pipeline needs them.
Keep SQL and Lua resources beside the driver that loads them.

## Local hooks

Run `lefthook run pre-commit` to check the staged index manually.
The hook checks staged whitespace, secret scanning (`gitleaks`), locked dependency restore, strict build, Roslyn `IDE0005` unused import checks and `codeint check --ignore-baseline`.
Partial commits run in a temporary checkout without stashing unstaged edits.

The pre-push hook checks outgoing commits with `python3 -B tools/services.py python3 -B tools/check.py verify`.
It runs all pre-commit checks, NuGet vulnerability scanning, Python tool self-tests, the full test suite against PostgreSQL, Redis and Azurite, and end-to-end NuGet packaging plus `Larasharp.Installer` smoke testing (`tools/verify_packages.py`).
The smoke test also follows [the tenancy guide](tenancy.md) in a second new application, so its samples must build and run.
The line before each C# sample of that guide names the file of the sample.

## GitHub Actions CI

Every pull request and push to `main` runs `.github/workflows/ci.yml`:

- `checks` (`ubuntu-latest`): secret scan (`gitleaks`), `lefthook validate`, `dotnet restore --locked-mode`, strict `dotnet build`, `dotnet format` (`IDE0005`), `codeint check --ignore-baseline`, NuGet vulnerability audit and Python tool self-tests.
- `test` (`ubuntu-latest`, `macos-latest`, `windows-latest`): cross-platform non-Docker test suite, Release NuGet pack for all 41 library packages and `Larasharp.Installer`, and installer end-to-end verification (`larasharp new DemoApp`, build, `about`, `contract:check`, `make:controller`, `contract:generate`, `DemoApp.Tests`).
- `integration-and-coverage` (`ubuntu-latest`): full test suite against PostgreSQL 19, Redis 8 and Azurite via `tools/coverage.py`, enforcing greater than 90% line, branch and method coverage per module across all 41 framework packages, `Application` and `Installer`.
- `apicompat` (`ubuntu-latest`, pull requests): `Microsoft.DotNet.ApiCompat.Tool` check against the latest published NuGet.org releases via `tools/apicompat.py`.

Mutation testing runs in `.github/workflows/mutation.yml` via Stryker.NET (`tools/mutation.py`): incremental (`--since`) on pull requests, full weekly on Sunday, and on-demand via `workflow_dispatch`.

## Dependency updates

Central package versions live in `Directory.Packages.props` using standard minimum-version SemVer ranges so published NuGet packages do not force exact diamond conflicts on consumers.
Each project's `packages.lock.json` pins the exact resolved dependency graph and package hashes for reproducible builds.
Use `dotnet restore --locked-mode` for everyday builds.

Every Monday at 09:17 Manila time, `.github/workflows/dependencies.yml` runs Renovate in read-only mode, audits vulnerable and deprecated packages, and tests candidate minor and patch updates against the full suite and installer E2E.
To adopt an update, edit `Directory.Packages.props`, run `dotnet restore --force-evaluate`, review the lockfile changes, verify `dotnet restore --locked-mode` and commit the manifest with all updated lockfiles.
