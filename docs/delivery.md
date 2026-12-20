# Delivery checks

Install Python 3.11 or newer, Git, the pinned .NET SDK, Lefthook 2.2.2, Gitleaks 8.30.1 and codeint 0.14.0.
Install Docker with Linux containers for integration tests or configure [disposable test services](services.md).
Run `lefthook install` once per clone.
If the SDK lives outside PATH, set `git config --local larasharp.dotnetRoot /absolute/path/to/dotnet-directory`.
Run commands from the candidate repository root.
Use the Python executable on your PATH, such as `python` on Windows.

## C# layout

Give each top-level class, interface, struct, enum, delegate or record its own file.
Match the filename to the declared type, including case.
Keep private implementation details nested when only the owning type uses them.
Use `Type.Part.cs` for partial declarations and leave generated files to their generators.

Start each namespace with the project’s `RootNamespace` and append each directory in order.
The application links `bootstrap/`, `config/` and `routes/` as `Bootstrap/`, `Config/` and `Routes/`.
For example, `routes/ApiRoutes.cs` declares `Larasharp.App.Routes`.
A generated Cedar application uses `Cedar.App.Routes` for the same file.

Keep application registration in the host.
Pass application callbacks into framework code when the pipeline needs them.
Keep SQL and Lua resources beside the driver that loads them.

## Before committing

Run `lefthook run pre-commit` to check the index manually.
The hook checks staged whitespace and reuses local build outputs when the working tree matches the index.
Partial commits run in a temporary checkout without stashing edits.
The fast suite excludes tests marked `Category=Integration`.
The gate checks the ledger, clock and environment access, staged secrets, locked build, codeint, discovery and xUnit results.

## Before pushing and in CI

The push hook reads outgoing revisions from Git and ignores branch deletions.
It uses the previous remote revision for existing branches and local `origin/main` for new branches.
Fetch before pushing so the accepted revision is available.
The hook runs the full suite with disposable services and extracts the previous gate when available.
It checks other revisions and dirty workspaces in isolation.

For manual verification, use a clean, disposable checkout of the exact combined candidate.
Fetch the accepted base commit and check it out separately in a trusted directory.
Keep the trusted directory outside the candidate.
Run the worker without write credentials or production secrets.
Use the same command locally and in CI.

```text
python3 -B tools/services.py python3 -B ../accepted/tools/factory/gate.py verify --base <accepted-commit>
```

Verification scans outgoing commits for secrets.
It also runs Factory tests, locked restore, NuGet vulnerability and license checks, evaluated references and template generation.
The gate runs the accepted suite first against its original sources, then against candidate files in `app/`, `bootstrap/`, `framework/`, `routes/`, `config/`, `lang/` and `database/`.
The original harness retains its own build settings and dependency pins.
A package change may need a compatible preparatory change first.
Missing, duplicate, skipped, filtered or failing tests block verification.
If an original test cannot compile or fails, treat the change as critical and block merging.
Land a compatible replacement regression first for intentional behavior changes.

For initial owner review only, run `python3 -B tools/services.py python3 -B tools/factory/gate.py verify`.
This omits baseline comparison and cannot establish trust.
The owner reviews the checks and records the accepted revision independently.
The Python adaptation retains the [Factory license](../tools/factory/LICENSE) from avidianity/factory at `67c961c`.

## Evidence and approval

Keep the gate output with both revisions, risk reasons, checks, case names and results.
Record approval source outside the checkout.
Recheck both revisions before merging and discard evidence after either changes.
Only allowlisted prose qualifies as routine.
Unknown paths, new claims and isolated added facts require regression evidence.
Treat ambiguous test edits, proof reductions, protected paths and security or schema changes as critical.
Path and source checks are conservative heuristics.
Raise the tier manually for sensitive behavior regardless of filenames.
An agent can self-approve green routine and elevated work within its authority.
Critical changes require a boundary or recovery test, recovery plan and explicit authenticated human approval.
Show the owner the diff summary, exact revisions, reasons, results and recovery plan.
The owner may approve their own change.
The gate never grants approval, merges or publishes.

## Unit proof

Track active milestones in [the ledger](../work/ledger.md) and completed milestones in [done](../work/done.md).
Record exceptions in [notes](../work/notes.md).
Use one row per stable framework unit in [unit tables](../work/units/host.md).
Declare xUnit cases with `[Fact(DisplayName = "LS-007__health")]`.
For multiple cases, use a comma and a space between complete names.

```text
| LS-007 | M1 | verified | - | PASS suite: LS-007__health, LS-007__missing | - |
```

Every declared display name must execute exactly once and pass.
Adding a unit requires no policy edit.
The full gate runs Roslyn IDE0005 for unused C# imports alongside codeint.
The full gate checks the OpenAPI snapshot and compares it with the accepted base when available.
Use `contract:check --released <file>` for a separate release snapshot.

## OpenTelemetry dependency check

The OTLP exporter shares namespaces with OpenTelemetry.
Codeint excludes only `OpenTelemetry.Exporter.OpenTelemetryProtocol` from dependency scanning.
The required `LS-003__exporter` test checks the compiled platform assembly for that reference.
Removing exporter use while retaining the package fails the test.
The package still passes through version, license and vulnerability checks.

## Dependency updates

Each direct NuGet dependency has one exact version in `Directory.Packages.props`.
For example, `[3.6.0]` permits only 3.6.0.
A bare `3.6.0` permits higher versions, so Factory rejects it.
Each project's `packages.lock.json` records the resolved dependency tree and package hashes.
Use `dotnet restore --locked-mode` for everyday builds.

Every Monday at 09:17 Manila time, Dependency review runs Renovate in a read-only GitHub Actions job.
Open the run summary for candidate versions and manual review items.
The job tests stable NuGet patch and minor updates together, including the OpenTelemetry packages.
It lists major versions, SDK updates and container changes separately.
The runner discards its local commit after verification.
No branches, pull requests or automatic merges are created.

To adopt an update, edit the exact version in `Directory.Packages.props`.
Run `dotnet restore --force-evaluate`, review the lockfile changes and run `dotnet restore --locked-mode`.
Commit the manifest with all changed lockfiles.
