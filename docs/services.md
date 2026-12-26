# Integration services

Run from the repository root with Python 3.11 or later, the repository's .NET SDK and a local Docker daemon.
Use Linux containers in Docker Desktop on Windows, macOS or Linux.
On Windows, replace `python3` with `py -3`.

```sh
python3 -B tools/services.py dotnet run --project tests -- -trait Category=Integration
```

The wrapper runs the supplied program directly and returns its exit code.
Python callers can use the same environment in a context manager.

```python
import subprocess
from tools.services import services

with services():
    subprocess.run(["dotnet", "run", "--project", "tests"], check=True)
```

The context modifies the process environment, so run concurrent suites in separate processes.
It restores the variables it sets and removes its containers on exit, including after test failures.
A killed run cannot remove its containers, so each container carries the label `larasharp.tests.owner` with the computer, process ID and start time of its run.
The next run removes the containers whose run has ended on the same computer, and no container without this label.
On macOS only the host name identifies the computer.
Two Macs with the same host name that share one Docker server could therefore remove each other's containers, so give them different names.
After a change of the host name, the containers of an earlier killed run stay, and you must remove them yourself.
On Windows the containers have no such label, so remove them yourself after a killed run.
Docker assigns random ports on 127.0.0.1.
Each container gets up to five minutes to pull and start, then 60 seconds to respond to a protocol probe.

## CI connections

Use only disposable test resources.
Tests create and drop databases, write cache entries and create and delete blob containers.
Supply connection strings through masked CI environment variables.
The wrapper passes child output through unchanged.

- `TEST_DATABASE_URL` takes an Npgsql maintenance connection with permission to create and drop databases.
- `DRIVER_POSTGRES` takes an Npgsql connection with permission to create tables and indexes.
- `DRIVER_REDIS` takes a StackExchange.Redis configuration string.
- `DRIVER_AZURE` takes an Azure Blob Storage connection string.

The wrapper trusts each nonempty value and skips Docker entirely when all four are present.
Missing PostgreSQL settings share one `postgres:19` container.
That container runs with disk flushing off and keeps its files in memory, because its databases are disposable.
The complete integration suite needs less than 1 GB of memory for these files.
Missing Redis and Azure settings start `redis:8-alpine` and `mcr.microsoft.com/azure-storage/azurite:latest` respectively.
Azurite runs only the Blob service and accepts newer SDK API versions.

## Coverage

Run `python3 -B tools/coverage.py` to build with locked dependencies and run the complete suite with integration services.
The script installs Coverlet Console 10.1.1 in a temporary directory and removes the tool and report on exit.
It measures the application and framework assemblies, excluding generated files under `obj`.
The full CI job requires line, branch and method coverage strictly above 90% for each framework module and for the application.
The check uses raw counts from Coverlet's native report before rounding.
A module with no branches reports branch coverage as `n/a`.
Missing assemblies, missing modules and empty line or method counts fail the check.
Coverage runs separately from the fast commit hook.

## Mutation testing

Run `python3 -B tools/mutation.py` to install Stryker.NET 5.2.0 in a temporary directory, build with locked dependencies and run mutation testing against `Larasharp.slnx` using [stryker-config.json](../stryker-config.json) and the Microsoft Testing Platform (`mtp`) runner.
By default the script runs the complete suite with integration services and removes the temporary tool and reports on exit.
Use `--module <Name>` (repeatable) or `--mutate <glob>` to target specific framework modules, `--since <git-ref>` to mutate only changed files, and `--fast` to skip Docker integration services and integration tests.
Pass `--min-score <percent>` to fail when any tested module drops below that score, `--report StrykerOutput/mutation-report.json` to save the Stryker JSON report inside the repository for `codeint check --mutation-report StrykerOutput/mutation-report.json`, and `--html <path>` to save the HTML report.
The `Mutation testing` workflow runs incremental mutation testing on pull requests, runs a full suite weekly and supports manual dispatch with module or fast options.
