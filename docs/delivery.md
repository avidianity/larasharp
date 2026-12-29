# Delivery checks

Install Python 3.11 or newer, Git, the pinned .NET SDK, Lefthook 2.2.2, Gitleaks 8.30.1 and codeint 0.15.0.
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

## What to run when

Run one test class while you edit.
Build first, because `dotnet test` does not run these suites:

```sh
dotnet build --no-restore
dotnet run --no-build --project tests/Unit -- -class "Larasharp.Tests.Unit.Queue.QueueManagerTests"
```

The filter accepts `*` at its start and end, and `-method` and `-namespace` work the same way.
Integration tests skip themselves without services, so put `python3 -B tools/services.py` before their command.

Run the affected tests before a commit and before a push of a branch:

```sh
python3 -B tools/check.py changed --dry-run
python3 -B tools/check.py changed
```

Run every test before `main` changes:

```sh
python3 -B tools/services.py python3 -B tools/check.py verify
```

Run coverage and the package checks before a merge:

```sh
python3 -B tools/coverage.py
python3 -B tools/verify_packages.py
python3 -B tools/verify_cells.py
```

## Published starter

Run `python3 -B tools/verify_aot.py --timeout 1200` for trimming.
Add `--native-aot` to publish the starter and the module checks with Native AOT.
Both runs exercise SQLite migrations, application and package commands, and the structured 404 response from the HTTP server.
The verifier counts every IL warning in the starter publish separately from the module smoke test.
It rebuilds shared projects in a separate directory so the module build cannot hide warnings.
The starter has no controllers.
These checks do not establish Native AOT support for arbitrary MVC controllers or application JSON types.

## Affected tests

`tools/check.py changed` compares the working tree with the merge base of `origin/main`, or of the ref in `--base`.
It counts commits, staged, unstaged and untracked files.
It prints the selected test folders with their reasons, and `--dry-run` stops there.
Then it scans for secrets, builds the solution and runs the selected tests with only the services that they need.
A skipped integration test fails the check, except on Windows.

`tools/affected.py` holds the rules:

- A changed module selects the test folders of its own name, of its drivers and of every module that depends on it through `ProjectReference`.
- A test folder that uses `Larasharp.App`, itself or through the test code that it uses, tests every module of the application.
- A test folder that imports a namespace of the changed module and names one of its types also runs, even when only the test code that it uses does so.
- A test folder that names a module which depends on the changed module also runs, because that module can call the changed one.
- A changed test folder selects itself and the test folders that use its code.
- The architecture tests always run when code changed, because they read the source of every module.
- A changed document selects the test folders whose C# code mentions its file name, and the self-test that reads it.
  Without such a reader it selects no suite.
  The same rule applies to every other changed file that is not C#, in addition to the rules of its folder.
- Every other path selects everything: build files, lockfiles, tools, `tests/Support`, `app/`, `config/`, `database/`, `routes/` and each path that no rule knows.

A change in a low module such as `Support` selects nearly every test, and the output says so.
Name a new test folder like its module, or add it to `OWNERS`; `tools/test_affected.py` fails otherwise.

Every change of code also runs `tools/test_affected.py`, which fails when a test is in a namespace that the filters do not select.

The selection reads names in source code and `ProjectReference` entries, and does not observe which code a test runs.
So it can miss a test that reaches the changed module only in one of these ways:

- Through a program that a script or another process starts, without a name of a module in the code of the test.
- Through a dependent module whose types the test never names, for example when `var` or a helper outside the `tests` folders hides them.
- Through a type whose name differs from its file name, when the test names nothing else of that module.
- Through a file whose name the test does not write in one string, for example when it lists a folder.
  `tools/test_affected.py` refuses this for the documents in `docs`, but recognizes only the usual ways to build a path.
- Through reflection, or a type that is registered or looked up by a string.

It does not check formatting, `codeint`, vulnerable packages or the packages themselves.
The full check before `main` covers all of these gaps except the packages, which CI checks.

## Local hooks

Run `lefthook run pre-commit` to check the staged index manually.
The hook checks staged whitespace, secret scanning (`gitleaks`), locked dependency restore, strict build, Roslyn `IDE0005` unused import checks and `codeint check --ignore-baseline`.
Partial commits run in a temporary checkout without stashing unstaged edits.

The pre-push hook reads the refs that Git sends and checks each outgoing commit, not the working tree.
Lefthook starts it as a script, because it skips a command when a remote branch already has the same files.
A push to `main`, of a tag or to any other ref that is not a branch runs `python3 -B tools/services.py python3 -B tools/check.py verify`.
A push of another branch runs `python3 -B tools/check.py changed` against the merge base with `origin/main`.
It runs the full check instead when that merge base is unknown or when the commit has no `tools/affected.py`.

`verify` runs all pre-commit checks, NuGet vulnerability scanning, the Python tool self-tests and the full test suite against PostgreSQL, Redis and Azurite.
With at least eight available cores, the integration tests run beside the other suites and the slow static checks.
With fewer cores, everything runs one after another.
The first failure stops the rest and prints its full output.
A skipped integration test fails the check, except on Windows, so `verify` needs the services.
A skipped test of another suite does not fail it, but the output names the test and what it needs, such as Node 26 and `npm ci --prefix tests/Interop/Echo` for the Laravel Echo tests.

`tools/verify_packages.py` runs in CI and not in the hook.
It packs the NuGet packages and tests `Larasharp.Installer` end to end.
It also follows [the tenancy guide](tenancy.md) in a second new application, so its samples must build and run.
In a third application it follows the parts of [the first guide of the cells](cells-guide.md) that write code: it builds the samples, runs both migrations, and sends the requests.
It does not run the Docker commands of that guide, because `tools/verify_cells.py` runs the same steps with its own application.
The line before each C# sample of these guides names the file of the sample.

`tools/verify_cells.py` also runs in CI and not in the hook.
It needs Docker.
It takes about five minutes on a fast computer, and longer on a slow or busy one.
It packs the NuGet packages, and builds an application in two versions, the [router](cells-router.md) and the [control tool](cells-control.md) from them.
Then it runs two [cells](cells.md) and two routers as real processes, with two PostgreSQL servers and Redis.
While two tenants get requests all the time, it deploys a version, moves tenants, restarts the central database, and kills a worker and a router.
At the end it compares every answer with the databases and with the jobs that ran.
`--keep <folder>` keeps the logs, the answers and the list of the jobs.

## GitHub Actions CI

Every pull request and push to `main` runs `.github/workflows/ci.yml`:

- `checks` (`ubuntu-latest`): secret scan (`gitleaks`), `lefthook validate`, `dotnet restore --locked-mode`, strict `dotnet build`, `dotnet format` (`IDE0005`), `codeint check --ignore-baseline`, NuGet vulnerability audit and Python tool self-tests.
- `test` (`ubuntu-latest`, `macos-latest`, `windows-latest`): architecture, unit and feature tests, Release NuGet pack for all library packages and `Larasharp.Installer`, and installer end-to-end verification (`larasharp new DemoApp`, build, `about`, `contract:check`, `make:controller`, `contract:generate`, `DemoApp.Tests`).
  No system of this job runs the integration tests, only `integration-and-coverage` does.
  The Windows and macOS jobs also leave out the steps of `tools/verify_packages.py` that need a PostgreSQL container: the migrations, the new tenant and the refused cell of [the cells guide](cells.md), the migrations and requests of [the first guide of the cells](cells-guide.md), and the translated queries on a real PostgreSQL server.
  There the translated queries on SQLite are compared with recorded PostgreSQL results.
  A few unit and feature tests check file permissions, open files and names that differ only in case, and pass without these steps on Windows, or on both systems.
  A failure of the macOS job does not fail the workflow.
- `cells` (`ubuntu-latest`): `tools/verify_cells.py`.
- `integration-and-coverage` (`ubuntu-latest`): full test suite against PostgreSQL 19, Redis 8 and Azurite via `tools/coverage.py`, enforcing greater than 90% line, branch and method coverage per module across all framework packages, `Application` and `Installer`.
- `apicompat` (`ubuntu-latest`, pull requests): `Microsoft.DotNet.ApiCompat.Tool` check against the latest published NuGet.org releases via `tools/apicompat.py`.

Mutation testing runs in `.github/workflows/mutation.yml` via Stryker.NET (`tools/mutation.py`): incremental (`--since`) on pull requests, full weekly on Sunday, and on-demand via `workflow_dispatch`.

## Dependency updates

Central package versions live in `Directory.Packages.props` using standard minimum-version SemVer ranges so published NuGet packages do not force exact diamond conflicts on consumers.
Each project's `packages.lock.json` pins the exact resolved dependency graph and package hashes for reproducible builds.
Use `dotnet restore --locked-mode` for everyday builds.

Every Monday at 09:17 Manila time, `.github/workflows/dependencies.yml` runs Renovate in read-only mode, audits vulnerable and deprecated packages, and tests candidate minor and patch updates against the full suite and installer E2E.
To adopt an update, edit `Directory.Packages.props`, run `dotnet restore --force-evaluate`, review the lockfile changes, verify `dotnet restore --locked-mode` and commit the manifest with all updated lockfiles.
