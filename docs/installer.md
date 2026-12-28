# Installer CLI

`Larasharp.Installer` ships the global `larasharp` .NET CLI tool for scaffolding standalone Larasharp applications.
Install the tool once and run it from any workspace directory.

```bash
dotnet tool install -g Larasharp.Installer
larasharp new DemoApp
```

The application references `Larasharp.Bootstrap`, JWT authentication, BCrypt hashing and the drivers you select.
The array cache, synchronous queue and all mail transports need no extra package.
To use database cache and queue, run `larasharp new Shop --database sqlite --cache database --queue database`.
Run `dotnet run --project app -- migrate` inside the new directory before using the queue.
PostgreSQL uses the same command after you configure database credentials.
With `--database none`, choose array or Redis cache and sync or Redis queue.
With `--queue redis` and PostgreSQL or SQLite, the installer includes `Larasharp.Queue.Database` and its migrations.
Run `dotnet run --project app -- migrate` to create the failed job and batch tables.
With `--database none`, Redis queues have no database for failed jobs or batches.

## Commands

- `larasharp new <name> [options]` scaffolds a new application into `<name>` (or the current directory when `<name>` is `.`).
- `larasharp --version` (`-V`) prints the installer version.
- `larasharp --help` (`-h`, `help`, `help new`, `larasharp new --help`) prints usage and option descriptions.

## Options

| Flag | Default | Description |
| --- | --- | --- |
| `--database`, `--db <postgres\|sqlite\|none>` | `postgres` | Database driver (`sqlite` scaffolds `DB_CONNECTION=sqlite` with SQLite starter migrations; `sqlite` supports both database cache and queue drivers, while `none` excludes both database drivers). |
| `--cache <array\|database\|redis>` | `array` | Cache store (`redis` enables `REDIS_CONNECTION=localhost:6379`). |
| `--queue <sync\|database\|redis>` | `sync` | Queue connection (`redis` enables `REDIS_CONNECTION=localhost:6379`). |
| `--mail <log\|array\|smtp\|sendgrid>` | `log` | Mail transport driver. |
| `--git` | off | Initializes a Git repository and creates an initial commit. |
| `--branch <name>` | `main` | Initial Git branch name validated against Git ref rules. |
| `--framework-version <version>` | installer version | Semantic version written to `Directory.Packages.props`. |
| `--source <path-or-url>` | none | Extra NuGet source written to `NuGet.Config` (relative paths resolve against the current working directory). |
| `--no-install` | off | Skips running `dotnet restore`. |
| `-f`, `--force` | off | Overwrites files in an existing non-empty target directory. |
| `-n`, `--no-interaction` | off | Disables interactive prompts and uses defaults for unspecified options. |

Duplicate options, including flag aliases such as `--db` with `--database` or `-f` with `--force`, are rejected.
Pass `--` to end option parsing before the target argument.

## Naming and directory safety

The installer converts the target directory name into a PascalCase ASCII C# root namespace.
Hyphens, underscores, dots, and spaces separate words (for example, `my-shop` becomes `MyShop`).

The installer rejects:

- Empty names, names without an ASCII letter, and names starting with a digit.
- Path traversal segments (`..`), filesystem roots, control characters, invalid cross-platform filename characters, and Windows reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`-`COM9`, `LPT1`-`LPT9`).
- Reserved root namespaces that collide with .NET, xUnit, or Larasharp host symbols (`System`, `Microsoft`, `Larasharp`, `Xunit`, `Console`, `Application`, `Program`, `Providers`, `Middleware`, `Http`, `TestApi`, `StarterTests`).
- Existing regular files at the target path, and existing non-empty directories unless `--force` is provided.

## Generated files and exit codes

Scaffolding writes `{Name}.slnx`, `Directory.Build.props`, `Directory.Packages.props`, `app/{Name}.App.csproj`, `tests/{Name}.Tests.csproj`, `bootstrap/`, `config/`, `routes/`, `database/`, `lang/en/`, `contract/openapi.json`, `global.json`, `.env.example`, an owner-only `.env` with a freshly generated 32-byte hexadecimal `FILESYSTEM_KEY`, `.gitignore`, `README.md`, and `NuGet.Config` when `--source` is supplied.
The project and namespace remain `{Name}.App`.
The published assembly is `{Name}.Host.dll`, so macOS can run the executable without treating it as an application bundle.
Run the scaffolded application with `dotnet run --project app -- serve` and run its test suite with `dotnet run --project tests`.

The installer exits `0` on success and `1` on invalid arguments, validation failures, I/O or permission errors, or failed `dotnet restore` and `git` commands.
