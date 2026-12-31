# SQL translation

`Larasharp.Database.Translation` is an optional package that translates an application's PostgreSQL migration and query `.sql` files into other SQL dialects.
It parses each PostgreSQL file once with `pgsqlparser` (`libpg_query`, the PostgreSQL 18 parser, MIT license) and sends the parsed AST to every selected target in a single run.
SQL inside C# interpolated strings (`SqlQuery`) is not translated by this package.

## Standalone tool project setup

`Larasharp.Bootstrap`, `Larasharp.Installer`, and `app/Larasharp.App.csproj` never reference `Larasharp.Database.Translation`.
Instead, a small console project at `tools/SqlTranslate/` references `Larasharp.Database.Translation` and runs without your application, configuration file, database, or `APP_KEY`.
The installer does not create this project, and the Larasharp repository does not contain a copy of it.
Create it in your own application once, with the two files below, and commit it.

Add the central package version in `Directory.Packages.props`, and use the same version as your other Larasharp packages:

```xml
<PackageVersion Include="Larasharp.Database.Translation" Version="0.5.4" />
```

Create `tools/SqlTranslate/SqlTranslate.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Larasharp.Database.Translation" />
  </ItemGroup>
</Project>
```

Create `tools/SqlTranslate/Program.cs`:

```csharp
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;

return await SqlTranslation.RunAsync(args, options =>
{
    options.AddTarget(new SqliteTranslationTarget());
}).ConfigureAwait(false);
```

The SQLite target skips unchanged installer migrations and published package migrations that need no translated file.
It checks the migration name and SQL against the original, so the timestamp from `migrations:publish` can differ.
For example, the translator reports this skip.

```text
Note: database/migrations/pgsql/20260101000001_jobs.sql [sqlite]: skipped this Larasharp migration, because SQLite has its own jobs migration.
```

- The installer files are `20260101000000_history.sql`, `20260101000001_jobs.sql`, `20261222000000_jobs_ready_index.sql`, and `20261227000000_cache.sql`.
- A handwritten SQLite version of such a file is used instead.
- Only an unedited file is skipped automatically.
  Whitespace and comments may differ.
- A file that you edited, for example with an extra column on `security_audit`, is refused with one message, because the edit can matter to your own SQL.
  Skip it with `options.SkipFile(...)`, or write the SQLite version by hand.
- A file from an older Larasharp version counts as edited too.
- Your own file with the same name is translated when it does not touch the schema `history` or `framework`.

For framework package authors, declare each PostgreSQL migration that needs no SQLite output in the owning package.
Create `Sql/pgsql/migrations/<name>.sqlite-skip` without the timestamp or sequence number.
Write the SQL fingerprint, schema and explanation on one line, separated by spaces.
Check the fingerprint against the original migration in `SqliteFrameworkMigrationTests`.

Because `app/Larasharp.App.csproj` never references `Larasharp.Database.Translation`, `dotnet restore app --locked-mode` and `dotnet publish app --no-restore -c Release` never include `Larasharp.Database.Translation`, `pgsqlparser`, or its native libraries.

## Running the translator

Run the tool from the repository root:

```text
dotnet run --project tools/SqlTranslate
dotnet run --project tools/SqlTranslate -- --from=pgsql --to=sqlite,mysql
dotnet run --project tools/SqlTranslate -- --check
dotnet run --project tools/SqlTranslate -- --base-path=/srv/shop
```

- `--from` selects the source driver folder (defaults to `SqlTranslationOptions.SourceDriver`, which is `pgsql`).
- `--to` selects a comma-separated list of target driver folders (defaults to all targets registered with `options.AddTarget(...)`).
  If no targets are registered and `--to` is omitted, the tool prints how to add targets and exits non-zero.
- `--check` writes nothing and exits non-zero when any generated file is missing, out of date, or left over after its source file was removed or skipped.
  Use `--check` in CI to keep committed generated files in sync with your PostgreSQL sources.
- `--base-path=<dir>` overrides the repository root directory (defaults to the current directory).

The tool translates all `.sql` files in `database/migrations/<from>/` and `database/queries/<from>/`, including `seed.sql`.
Set `options.DatabasePath` to translate another folder than `database`, as shown in [Tenant databases](#tenant-databases).
A missing or empty source folder is an error, including under `--check`.
Nothing is written unless every chosen target succeeds for every file.
Writes happen in two phases: all temporary sibling files are written first, and then renamed into place, with cleanup and clear reporting if an I/O error occurs.

## Tenant databases

An application with [tenants](tenancy.md) keeps the SQL files of the tenant databases in `database/tenant/migrations/<driver>/` and `database/tenant/queries/<driver>/`.
They describe another database than the central files, so translate them in a run of their own in `tools/SqlTranslate/Program.cs`:

```csharp
var central = await SqlTranslation.RunAsync(args, options =>
{
    options.AddTarget(new SqliteTranslationTarget());
    options.SkipFile("sqlite", "20270101000000_create_tenancy_tables.sql", "tenant:install writes the SQLite version");
}).ConfigureAwait(false);

var tenant = await SqlTranslation.RunAsync(args, options =>
{
    options.DatabasePath = "database/tenant";
    options.AddTarget(new SqliteTranslationTarget());
}).ConfigureAwait(false);

return Math.Max(central, tenant);
```

- `DatabasePath` is a folder below the base path that contains `migrations` and `queries`, and it defaults to `database`.
- Each run knows only its own tables, checks only its own folders and has its own `SkipFile` entries.
  Skip the history migration that `tenant:install` copied to the tenant folder in the second run as well.
- Both runs read the same arguments, so `--check` covers both.
- The PostgreSQL migration that `tenant:install` creates uses the schema `framework`, so skip it with its own file name.
  Run `tenant:install` once with SQLite as the default connection to get the SQLite version.

## Generated files and handwritten overrides

Commit generated files alongside your PostgreSQL sources.
Every generated file begins with a four-line header:

```sql
-- Generated by Larasharp.Database.Translation. Do not edit.
-- Source: database/migrations/pgsql/20260101000001_accounts.sql
-- Source-Hash: <sha256-of-normalized-source>
-- Body-Hash: <sha256-of-normalized-body>
```

- A file with no header, or a file whose body no longer matches `Body-Hash`, is treated as handwritten and is never overwritten or deleted.
- A handwritten migration with the same filename counts as your own version for that target, so PostgreSQL-only constructs in the source file do not fail translation for that target.
- A handwritten migration without a PostgreSQL source with the same name is read too, in the order of the filenames.
- When a handwritten file still carries an original `Source-Hash` from before it was edited and the source file has changed since, the command reports that the source changed since generation.
- Unmodified generated files whose source file was removed are deleted on normal runs and reported as orphaned by `--check`.

### Handwritten SQLite migrations and later table rebuilds

SQLite can change some parts of a table only by a rebuild, which creates the table again from the PostgreSQL migrations.
A rebuild would undo the columns, indexes, and triggers that a handwritten SQLite migration added or dropped.
The translator therefore reads every handwritten SQLite migration and treats each table that it names as unknown from then on.

- A table counts as named when it appears anywhere in the file, including in a trigger body or a view.
- A named index or view stands for the tables that it belongs to or reads, so `DROP INDEX accounts_email_idx` makes `accounts` unknown.
- Renaming a table or column also makes the tables that reference it unknown.
- Every later rebuild is refused after a file that the translator does not understand, such as one with an unclosed quote, `ATTACH`, `PRAGMA writable_schema`, or `DROP INDEX` with an unknown name.
- `CREATE OR REPLACE VIEW` is refused for a view that a handwritten migration names, because SQLite must drop the view together with its triggers.

A later migration that rebuilds an unknown table fails with an error, and you write that migration by hand as well.
A query that needs the column types of an unknown table can also be refused, because the translator no longer knows them.

## Skipping whole files and individual statements

To skip an entire PostgreSQL file for a target without modifying the source file, call `options.SkipFile(target, fileName, reason)` in `tools/SqlTranslate/Program.cs`:

```csharp
options.SkipFile("sqlite", "20270301000000_reporting.sql", "the reporting functions exist only in PostgreSQL");
```

- A skipped file is not written for that target, and any existing unmodified generated file is removed as an orphan (or reported under `--check`).
- If a handwritten target file exists with the same filename, it is kept and used.
- Naming a file that does not exist is an error so stale entries do not go unnoticed.
- A table that a skipped file can change is marked unknown for later migrations, just like after a handwritten migration.

To skip a single statement inside a file, place a `-- +translate skip <target>: <reason>` comment directly above it:

```sql
-- +translate skip sqlite: triggers are not needed in SQLite unit tests
create trigger audit_append_only before delete on audit_log
for each statement execute function prevent_delete();
```

A non-empty reason after `:` is required, and the directive applies only to the next statement in the same section (`Up` or `Down`).
Adding a skip comment to a migration that has already been applied changes the file's checksum and causes `MigrationRunner` drift; use `options.SkipFile(...)` for already-applied migrations instead.
Directives are read only from SQL line-comment tokens, never from inside string literals, dollar quotes, or block comments.
The generated file keeps a comment noting what was skipped and why:

```sql
-- +translate skipped (sqlite): triggers are not needed in SQLite unit tests
```

### History triggers

The translator leaves out every `after ... for each row` trigger that executes `history.capture()`, and the matching `drop trigger`, without a skip comment.
The tool says so once per file:

```text
Note: database/migrations/pgsql/20260101000002_invoices.sql [sqlite]: left out the history.capture() triggers, because the change history exists only in PostgreSQL.
```

PostgreSQL rejects a write to such a table outside `WithContextAsync`, because the trigger needs an actor.
SQLite has no trigger and accepts that write, so run at least one test of each write path on PostgreSQL.

A `before` trigger with this function is refused, because the function returns null and PostgreSQL then skips the row.
When any of your files defines another `history.capture()`, its triggers can do anything, so the translator refuses them like every other trigger.
This includes a skipped file, a handwritten file, and a definition inside a `do` block.

### What a skipped statement does to its table

The translator no longer knows a table after a skipped statement that could change its columns, types, constraints, or rows, such as `alter table ... add column`, `create unique index`, or `update`.
It then refuses a later rebuild of the table and each query that needs the column types.
These skipped statements keep the table known, and the same rule applies to each statement in a skipped file:

- `create trigger`, `drop trigger`, and `alter trigger ... rename`.
- `comment`, `grant`, `revoke`, `alter default privileges`, `security label`, and `alter ... owner to`.
- `create policy`, `alter policy`, `drop policy`, and `alter table ... enable`, `disable`, `force`, or `no force row level security`.
- `alter table ... enable trigger` and `disable trigger`.
- `create statistics`, `alter statistics`, `drop statistics`, `analyze`, `vacuum`, `reindex`, `cluster`, and `lock table`.
- `alter table` with only storage settings, such as `set (fillfactor = 70)`, `set tablespace`, `set logged`, or `alter column ... set statistics`.
- `create index` without `unique`.
  Skip a later `drop index` for the same index too, because SQLite has no such index.

An `alter table` with several actions keeps the table known only when each action is in this list.

A skipped `do` block, `call`, or function call can hide a change such as `alter table ... drop column`.
The translator no longer knows each table whose name occurs in the text of the block or in the arguments of the function.
It cannot find a table that this text does not name, such as in `select upgrade_all()`.
Skip the later migrations of such a table too, or write them by hand.

## SQLite target options

The SQLite target exposes two opt-in options on `SqliteTranslationOptions` passed to `SqliteTranslationTarget`, both disabled by default:

```csharp
options.AddTarget(new SqliteTranslationTarget(new SqliteTranslationOptions
{
    AllowBinaryTextOrder = true,
    AllowApproximateNumeric = true,
}));
```

- `AllowBinaryTextOrder`: allows `ORDER BY`, `<`, `<=`, `>`, `>=`, `BETWEEN`, `MIN`, `MAX`, `GREATEST`, and `LEAST` on `text` columns without `COLLATE "C"`.
  Enable this only if your PostgreSQL database uses `C` or `POSIX` collation; otherwise SQLite binary UTF-8 order will differ from PostgreSQL locale order.
- `AllowApproximateNumeric`: accepts two kinds of decimal columns.
  `numeric(p, s)` and `decimal(p, s)` with `p <= 15` give the same decimals as PostgreSQL, or an error; see [Decimal columns](#decimal-columns).
  Unscaled `numeric`/`decimal` columns, arithmetic and comparisons of `double precision` with decimal literals (`n > 1.5`), and arithmetic such as `sum(bigint) / n` are approximate 64-bit floating point.
  Enable the option only when approximate results are acceptable in tests for that second kind, because `0.1 + 0.2 = 0.3` is false there.
  Decimal constants keep the digits that they are written with, so `sum(0.1)` over three rows is 0.3, but `avg(0.1)` is approximate.

## SQLite target semantics

The built-in `sqlite` target produces SQL compatible with `Larasharp.Database.Sqlite`.
Every handled PostgreSQL AST node passes through a central fail-closed field guard, and type conversions, parameter normalizations, arithmetic, concatenation, timestamp defaults, and `ALTER COLUMN TYPE` rules live in a single conversion table (`Comparison`, `Implicit`, `Assignment`, and `ExplicitCast` contexts).
When an operand type is unknown or a conversion is not in the table, translation fails instead of guessing.
Where only the value decides, the generated SQL checks it at run time and raises an error on SQLite, as PostgreSQL does.
SQLite has no function that raises an error in a query, so such an error reads `bad JSON path: 'integer out of range: 3000000000'`:

- **Timestamps, dates, and times**: `now()` and `current_timestamp` translate to `strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')`, matching `SqliteDatabaseDriver`'s fixed-width UTC ISO-8601 format (`yyyy-MM-ddTHH:mm:ss.fffffffZ`).
  `now()` has millisecond precision on SQLite whereas bound `DateTime` values have microsecond precision; if a test captures `DateTime.UtcNow` before an insert and checks `created_at >= start`, truncate `start` to milliseconds first.
  `timestamptz` literals and `date`/`timestamp` conversions to `timestamptz` assume a UTC PostgreSQL session.
  `SqliteDatabaseDriver` converts `DateTime` with `Kind=Local` to UTC, truncates `DateTimeOffset`, `DateTime`, `TimeOnly`, and `TimeSpan` values to microsecond precision (matching PostgreSQL), and formats `TimeOnly` and non-negative `TimeSpan` values under 24 hours as `HH:mm:ss.fffffff`.
  Negative `TimeSpan` values and `TimeSpan` values of 24 hours or more bound to a translated `time` column are rejected by the column `CHECK` constraint.
  Untyped string literals in comparisons, `IN`, `BETWEEN`, `COALESCE`, `NULLIF`, `CASE`, `GREATEST`, `LEAST`, `LAG`/`LEAD` defaults, `VALUES`, set operations, `INSERT`, `UPDATE`, `DEFAULT`, and casts are rewritten through the conversion table into the driver's fixed-width formats (`yyyy-MM-dd`, `HH:mm:ss.fffffff`, `yyyy-MM-ddTHH:mm:ss.fffffff`, `yyyy-MM-ddTHH:mm:ss.fffffffZ`).
  `now()::date` and `timestamp`/`timestamptz` casts to `date` translate to `date(...)`, and `date default now()` translates to `(date('now'))`.
  Date subtraction (`date - date`) uses `CAST(julianday(a) - julianday(b) AS INTEGER)`, and `date +/- integer` uses `date(d, '+/-n days')`.
  Week, day, hour, minute, and second intervals (also written `mon`, `hr`, `min`, and `sec`) with one whole number and one unit are supported and preserve the exact sub-second fraction using `substr(..., 20)`; month and year intervals on `date` and `timestamp` use SQLite's `'floor'` modifier (SQLite 3.46+) and return `timestamp` to match PostgreSQL end-of-month clamping; month/year intervals on `timestamptz` and timestamp subtraction are refused.
  Date arithmetic with a result outside the years 1 to 9999 raises an error on SQLite, although PostgreSQL accepts later years.
  `date_trunc` (`year`, `quarter`, `month`, `week`, `day`, `hour`, `minute`) is supported on `timestamp` (and on `timestamptz` with `AT TIME ZONE 'UTC'` or as `date_trunc('day', col, 'UTC')`), `extract` (`year`, `quarter`, `month`, `day`, `hour`, `minute`, `dow`, `isodow`, `doy`) is supported when cast to integer (`EXTRACT(...)::int`), `to_char` is supported for `'YYYY'`, `'YYYY-MM'`, and `'YYYY-MM-DD'`, and `date::text` preserves the `yyyy-MM-dd` text value.
  Type modifiers on `time(p)`, `timestamp(p)`, and `timestamptz(p)`, literals with more than 6 fractional digits, timestamp literals without a date (such as `'10:00'::timestamptz`), `time '24:00'`, and casting time/timestamp/timestamptz values to `text` are refused.
- **UUIDs**: `gen_random_uuid()` translates to a pure SQLite RFC 4122 v4 UUID expression using `randomblob`.
  `SqliteDatabaseDriver` binds `Guid` values as lowercase hyphenated text (`D`), and UUID literals and casts are normalized to lowercase across all unified expressions and assignments.
- **Booleans**: `boolean` columns map to `INTEGER`, `true`/`false` and boolean string literals (`'true'`, `'false'`) map to `1`/`0` across all unified expressions and assignments, and `IS TRUE`/`IS FALSE`/`IS NOT TRUE`/`IS NOT FALSE` map to SQLite `IS 1`/`IS 0`/`IS NOT 1`/`IS NOT 0`.
  Boolean-to-text assignments and casts emit `(CASE WHEN x IS NULL THEN NULL WHEN x <> 0 THEN 'true' ELSE 'false' END)`.
- **Decimals (`numeric`, `decimal`) and decimal literals**: refused by default because SQLite has no exact fixed-point decimal type.
  Enable `SqliteTranslationOptions.AllowApproximateNumeric` to use [`numeric(p, s)`](#decimal-columns), or store minor units as `bigint`.
  Division involving unscaled `numeric` or `double precision` casts operands to `REAL` so `5::numeric / 2` evaluates to `2.5`.
  `SqliteDatabaseDriver` binds `decimal` values as exact text so round-trips through `TEXT` columns preserve full decimal precision; in numeric comparisons and arithmetic, the translator converts text-bound numeric parameters with `CAST(@p AS REAL)`.
  `real` (`float4`) is refused because SQLite only has 64-bit `REAL` (`double precision`).
- **`LIKE`, `ILIKE`, `lower`, and `upper`**: require text operands (non-text operands such as `n LIKE '5'` or `length(n)` are refused).
  PostgreSQL `LIKE` is case-sensitive whereas SQLite `LIKE` is case-insensitive for ASCII by default.
  Literal `LIKE` patterns translate to case-sensitive `GLOB` with escaping of `*`, `?`, and `[`; dynamic `LIKE` patterns and patterns ending with an unescaped `\` are refused.
  `ILIKE` translates to `(lower(lhs) LIKE lower(rhs) ESCAPE '\')`.
  Non-ASCII literals in `ILIKE`, `lower()`, and `upper()` are refused; for non-ASCII column data, SQLite's built-in `lower()` and `upper()` only fold ASCII letters.
- **`ORDER BY`, `NULL` ordering, and text collation**: PostgreSQL defaults to `ASC NULLS LAST` and `DESC NULLS FIRST`, so the translator always emits explicit `NULLS FIRST`/`NULLS LAST`.
  Names and positions resolve as in PostgreSQL:
  - A bare name in `ORDER BY` or `DISTINCT ON` is an output column first and a table column second.
  - A bare name in `GROUP BY` is a table column first and an output column second.
  - A name inside a larger expression, and every name in a window or aggregate `ORDER BY`, is a table column.
  - An integer is an output position in `ORDER BY`, `GROUP BY`, and `DISTINCT ON`, also when the `SELECT` list contains `*`.

  Ordering or range comparisons on `text` require `COLLATE "C"`/`"POSIX"` (translated to `COLLATE BINARY`) or `AllowBinaryTextOrder = true`.
  Locale-specific collations such as `COLLATE "en_US.utf8"` are refused.
- **`GREATEST` and `LEAST`**: unify operands through the conversion table, require orderable types, and translate to `MAX(coalesce(a, b), coalesce(b, a))` (and `MIN`) so `NULL` arguments are ignored unless all arguments are `NULL`.
- **Casts, numbers, and functions**: `int4`-to-`boolean` explicit casts translate to `(x <> 0)`, `boolean`-to-`text` uses `CASE`, and every `varchar(n)` cast applies `substr(x, 1, n)` (including casts from integers and booleans).
  `varchar(n)` literal assignments with extra trailing spaces are trimmed to `n` characters (matching PostgreSQL); literal assignments with non-space characters beyond `n` are refused.
  Plain column or literal `double precision` casts and assignments to integer columns use banker's rounding (`CASE WHEN abs(x - trunc(x)) = 0.5 THEN CAST(2 * round(x / 2.0) AS INTEGER) ELSE CAST(round(x) AS INTEGER) END`); non-trivial expressions that would be evaluated more than once are refused.
  Explicit casts to a narrower integer type (`bigint::integer`) and from `double precision` to an integer type raise an error when the value is out of range.
  `floor`, `ceil`, and `sign` return `double precision`.
  `sum(bigint)` is `numeric` in PostgreSQL and a 64-bit integer in SQLite.
  It is accepted in `COALESCE(sum(bigint), 0)`, comparisons, casts, and `+`/`-`/`*` with integers, and raises an error on SQLite when a result does not fit in 64 bits.
  Division such as `sum(bigint) / 2` is refused, because PostgreSQL returns an exact decimal; write `sum(bigint)::bigint / 2` for integer division.
  `avg` of integers is `numeric` in PostgreSQL and `double precision` in SQLite, so further arithmetic with it is refused unless you cast it to `double precision` or enable `AllowApproximateNumeric`.
  A cast of such an average to an integer type rounds halves away from zero, as `numeric` does, and raises an error on SQLite when the average is too large to round exactly (above 2147483648).
  The .NET type of these results differs: a reader returns `decimal` on PostgreSQL, but `long` for `sum(bigint)` and `double` for `avg` on SQLite.
  Read them into a declared numeric type, or cast them in SQL (`sum(b)::bigint`, `avg(n)::double precision`), so both databases give the same .NET type.
  `position(a IN b)` and `strpos(b, a)` translate to `instr(b, a)`, and `concat_ws(sep, ...)` translates to SQLite's built-in `concat_ws(...)`.
  Bit shifts (`<<`, `>>`), `'nan'::float8`, `'infinity'::float8`, `round()` of `double precision`, non-integer modulo (`%`), `min(boolean)`/`max(boolean)`, `min(uuid)`/`max(uuid)`, negative or dynamic `left()`/`substr()` positions, and regex `substring(s FROM pattern)` are refused.
  Hex `bytea` literals (`'\x...'`) translate to `X'...'`; escape-format `bytea` literals are refused.
  Integer division (`5 / 2 = 2`) and floating-point division match PostgreSQL.
  Division by zero raises an error on both databases, also for `%`, `mod()`, and rounded quotients, and `NULL / 0` is `NULL`.
  See [Errors at run time](#errors-at-run-time) for queries that avoid the error with a condition.
- **String concatenation**: `||` requires at least one text operand (`n || n` is refused) and accepts only text and integer operands; `concat(...)` accepts only text and integer operands.
- **JSON (`->` and `->>`)**: requires a `json` or `jsonb` column and a constant string key or non-negative integer index.
  String keys are quoted as JSON paths (`$."key"`), and `->>` uses `CASE json_type(...)` so booleans return `'true'`/`'false'`, integers return text, and `null` returns SQL `NULL`.
  `->>` on an array or object returns the same JSON with different spacing: `jsonb` gives `{"x": 1, "y": 2}` and `json` keeps the text as written on PostgreSQL, but SQLite gives `{"x":1,"y":2}`.
  Parse such a result as JSON instead of comparing its text.
  `jsonb` read as raw text keeps the text as written in SQLite (PostgreSQL normalizes key order and whitespace); deserialized JSON values are equal.
  Whole-document `jsonb` equality (`j = '...'`), JSON literals with duplicate object keys, and JSON literals with scientific-notation numbers (`1e2`) are refused.
  Stored or bound JSON text with duplicate keys or scientific notation is not normalized by SQLite.
- **Type and constraint enforcement**: primary keys always emit `NOT NULL` (and non-autoincrement integer keys use `INT PRIMARY KEY NOT NULL` so `NULL` is rejected instead of auto-generating a rowid).
  Typed columns emit `CHECK` constraints (`typeof`, `smallint`/`integer` ranges, `varchar(n)` length, `json_valid`, UUID format, ISO date/time checks) so invalid values fail on SQLite just as on PostgreSQL.
  `now()`, `current_timestamp`, `current_date`, `current_time`, and `gen_random_uuid()` inside `CHECK` constraints are refused.
  Inline named constraints (`CHECK`, `UNIQUE`, `PRIMARY KEY`, `FOREIGN KEY`) keep their names so `ALTER TABLE ... DROP CONSTRAINT` finds them.
  Table, column, index, and view names starting with `sqlite_`, tables or columns differing only by case, and `DROP TABLE` on a table still referenced by another table's foreign key are refused.
  `WHERE`, `HAVING`, and `FILTER (WHERE ...)` reject known non-boolean expressions.
  `GENERATED ... (START WITH ...)`, explicit inserts into `GENERATED ALWAYS AS IDENTITY`, `MATCH FULL`, `ON DELETE SET NULL (cols)`, `NOT ENFORCED`, and `NOT VALID` constraints are refused.
- **Parameters and .NET bound types**: named `@param` parameters are preserved as `@param`; positional `$1, $2` parameters translate to `@p0, @p1`.
  Temporal parameters are normalized with `CASE WHEN length(@p) = 10 THEN @p || 'T00:00:00.0000000' ELSE rtrim(@p, 'Z') END` (with `'Z'` appended for `timestamptz`), and comparisons with `date` columns widen the `date` side to `d || 'T00:00:00.0000000'` so `DateOnly` and `DateTime` (at midnight or with a time-of-day) match PostgreSQL.
  A parameter with a cast to `date`, `timestamp`, or `timestamptz` must hold a day and a time that exist, so `2026-02-30` raises an error.
  The hour `24` raises an error on SQLite, although PostgreSQL reads it as midnight of the next day.
  Assignments to `date` columns use `COALESCE(date(@p), @p)` so invalid non-date text is rejected by the column `CHECK` constraint instead of silently becoming `NULL`.
  `COALESCE`, `GREATEST`, `LEAST`, `CASE`, and `NULLIF` combining a `date` with an untyped parameter are refused because PostgreSQL's result type depends on the bound .NET type; cast the parameter explicitly (`CAST(@p AS date)`).
  Bind `string` for `text` columns, `Guid` for `uuid`, `bool` for `boolean`, `DateOnly` or `DateTime` for `date`, `TimeOnly` or `TimeSpan` for `time`, `DateTime`/`DateTimeOffset` for `timestamp`/`timestamptz`, and `int`/`long`/`double`/`decimal` for numeric columns.
  Parameters can be cast to `smallint`, `integer`, `bigint`, `double precision`, `boolean`, `uuid`, `text`, `date`, `timestamp`, and `timestamptz`, such as `@p::int IS NULL OR col = @p`.
  The generated SQL checks the bound value and raises an error on SQLite when it does not have the declared type.
  Text for a numeric type may hold one sign, digits, and one point, such as `-12.50`.
  Other text raises an error on SQLite, also the forms ` 1 `, `1e3`, `1_000`, and `NaN` that PostgreSQL accepts.
  A negative `LIMIT` or `OFFSET` raises an error, as on PostgreSQL.
  A plain parameter in `LIMIT` or `OFFSET` must be an integer on SQLite, and a `decimal` or `double` raises an error there.
  The same applies to integer arithmetic on parameters, such as `limit @size offset (@page - 1) * @size`, also with a cast of the result to an integer type.
  With a cast, SQLite rounds as PostgreSQL does: `limit @take::numeric` reads `decimal` 2.5 as 3, and `limit @take::float8` reads `double` 2.5 as 2.
  A parameter can follow an operator without a space (`n<@p`), as Npgsql allows.
  `x = ANY(@ids)` and `x <> ALL(@ids)` are supported in boolean conditions (`WHERE`, `ON`, `HAVING`, `FILTER`), also with an array cast (`@ids::bigint[]`), using `json_each(@ids)` with explicit `NULL` array guards; `SqliteDatabaseDriver` encodes arrays and lists of `short`, `int`, `long`, `string`, `Guid`, `Ulid`, and typed IDs (`EntityId<T>`, `IntId<T>`, `UlidId<T>`) as JSON arrays using `Utf8JsonWriter` without reflection.
- **Schemas**: unqualified names and `public.` are accepted (`public.` is stripped).
  All other schemas (such as `history` or `framework`) are refused.
- **Repeated column names**: when the first branch of a `UNION ALL` has a right or full join and returns two columns named `id`, SQLite names the second one `id:1`; give each column its own alias.
- **Comments on objects**: `COMMENT ON ...` statements are dropped with a note comment because SQLite has no `COMMENT ON` statement and object comments carry no runtime behavior.
- **`CREATE INDEX CONCURRENTLY`**: `CONCURRENTLY` is stripped because SQLite builds indexes synchronously; `-- +migrate NoTransaction` is preserved.
- **Table rebuilds**: constraints and indexes are kept as AST nodes in the catalog so `RENAME TABLE` and `RENAME COLUMN` update dependent constraints, foreign keys, and indexes accurately and allow later rebuilds.
  `DROP COLUMN` removes dependent indexes (plain, unique, partial, expression) and constraints from the catalog and rebuilds; dropping a column referenced by another table's foreign key is refused.
  Dropping a key constraint or unique index that a foreign key uses is also refused.
  Adding a `STORED` generated column rebuilds the table, because SQLite can add only `VIRTUAL` ones in place.
  `ADD COLUMN` puts the new column in scope for its own `CHECK` constraint, and `ADD COLUMN` with `REFERENCES` and a non-NULL `DEFAULT` uses a rebuild.
  `ALTER COLUMN TYPE` allows only integer widening (`smallint` to `integer`/`bigint`, `integer` to `bigint`) and `text`/`varchar` widening (`varchar(n)` to `text` or `varchar(m)` with `m >= n`), and `numeric(p, s)` widening that keeps every digit.
  Rebuilds emit `-- +migrate WithoutForeignKeys` and carry over `sqlite_sequence` for identity columns.
  A migration with a rebuild runs without foreign keys for the whole file, so `ON DELETE` and `ON UPDATE` actions do not run in it.
  In such a file, these writes are refused before and after the rebuild when a foreign key with `CASCADE`, `SET NULL`, or `SET DEFAULT` references the table: `DELETE`, and `UPDATE` or `ON CONFLICT DO UPDATE` of a referenced column.
  Put the rebuild and the write in separate migration files.
  Rebuilds are refused when the table was touched by a handwritten migration or skipped statement (including `DROP TABLE`, `ALTER TABLE`, and `RENAME`), has generated columns, or is referenced by a view.
  `ALTER COLUMN ... TYPE ... USING` and combining a rebuild with `-- +migrate NoTransaction` are also refused.

## Errors at run time

A division by zero or a cast out of range raises an error on PostgreSQL, and the generated SQL checks for it.
The check fails for the same rows as on PostgreSQL, and a condition that excludes a row also prevents the error:

```sql
select id, m <> 0 and n / m > 1 as is_high from e;
select id from e where n / m > 1 and m <> 0;
select sum(n / m) filter (where m <> 0) over () from e;
```

- **Values**: PostgreSQL evaluates `and` and `or` from left to right in a select list, `CASE`, `FILTER`, `ORDER BY`, a `CHECK` constraint, an index, a generated column, and `SET`, and so does the generated SQL.
- **Filters**: in `WHERE`, `HAVING`, and `ON`, the generated SQL evaluates the conditions with a check last.
  It also uses the conditions of inner joins, and the outer conditions on a subquery, view, or CTE that PostgreSQL merges into the query.
  A divisor that `WHERE` or `CASE WHEN` compares with a constant, such as `visits > 0`, needs no check.
- **Columns that nobody reads**: a `SELECT` statement does not check a column that it never reads from a subquery, view, or CTE without a set operation, `DISTINCT`, or a `WINDOW` clause, because PostgreSQL does not compute such a column.
  With `sum(n) * 100 / sum(m) as rate` in the view `rates`, `select g, c from rates` returns rows, and `select rate from rates` raises the error.
  The select list of a plain `EXISTS` counts as unread.
  The check stays in a CTE that is `MATERIALIZED`, read twice, or calls `gen_random_uuid()`.
- **Statements that fail only on SQLite**: the generated SQL keeps the check in every other case, so SQLite can raise an error for a column that PostgreSQL does not compute.
  This applies to every column that `INSERT`, `UPDATE`, or `DELETE` reads through a subquery, view, or CTE.
  It applies to an unread column with a window function, and to an unread column of `DISTINCT ON`.
  It applies to `EXISTS` with a grouped, sorted, or limited query.
  It applies to every column of `UNION`, `UNION ALL`, `INTERSECT`, and `EXCEPT`, for example when `union all` adds a total row to the rates of each group; write `nullif(sum(m), 0)` there.
  It applies to a query with a `WINDOW` clause.
  It applies to a column that only the condition of an outer join reads, when PostgreSQL removes that join.
  It applies to a view that reads another view, when a later migration replaces the inner view by one that can raise an error.
  Write `nullif(m, 0)` for the divisor to avoid the error on both databases.
- **Statements that fail only on PostgreSQL**: PostgreSQL chooses the order of filters and joins, so it can raise an error for a row that a later condition or join excludes, and SQLite returns the rows.
  It can also raise an error for a column of a CTE that the query reads twice, for a row that the query does not use.
  It computes the expressions of a named window that no function uses, and SQLite does not.
  In `UPDATE` and `DELETE`, it can raise an error for an unread column of a subquery with `LIMIT`, or of a `UNION ALL` without groups, because it reads whole rows there and SQLite does not.
  For `create index ... where n / m > 1 and false`, PostgreSQL computes the division, and SQLite does not.
  PostgreSQL also computes an expression that holds only constants and parameters before it reads a row, so `case when id > 100 then 1 / @p::int end` fails there for 0 even when no row has such an id.
  Write the condition into a `CASE`, or use `nullif(m, 0)`, when a query must not depend on this order.
- **Constants**: a constant zero divisor and a constant outside the range of its cast are refused, because PostgreSQL fails even when no row needs the value.
  A divisor such as `length('ab')`, which only PostgreSQL can compute, is refused too.
- **Virtual columns**: a `VIRTUAL` generated column that can raise an error is refused, because SQLite computes it when a row is written, and PostgreSQL when a query reads it.
  Use `STORED` or `nullif(m, 0)`.
- **Window functions**: `lag`, `lead`, `first_value`, `last_value`, and `nth_value` compute an argument that can raise an error only for the row that they read, as PostgreSQL does.
  They refuse such an argument when it contains a subquery or `random()`, when the offset is not a constant, or when it reads a column of a subquery, view, or CTE whose expression can raise an error.
  Exclude the error where the column is computed, for example with `where visits > 0` or `nullif(visits, 0)`.
  Other window functions refuse such an argument when their frame does not contain the current row.
- **Views**: a view whose filter or column can raise an error is written into each query that reads it.
  After a rename of its table or column, and in a query whose CTE has the name of a table in the view, a view with such a filter is refused.
  A view with only such a column stays a plain view there, and SQLite can raise the error for a column that the query does not read.
  Write `nullif(sum(m), 0)` in the view to avoid the error on both databases.
- **Size**: a check repeats its operands, so an expression that needs more than 100,000 characters is refused.
  Compute the inner part in a subquery, or write `nullif(m, 0)` for the divisors.

## Decimal columns

With `AllowApproximateNumeric`, a price column needs no handwritten migration:

```sql
create table products (
    id bigint generated always as identity primary key,
    price numeric(12, 2) not null default 0
);
```

SQLite stores the value as a 64-bit floating-point number.
Such a number identifies every decimal with at most 15 digits, so a value read as `decimal` equals the PostgreSQL value.
The generated SQL calculates with whole units of the last decimal, such as cents, and rounds halves away from zero as PostgreSQL does.

- **Writes**: SQL constants and SQL expressions are rounded to the scale of the column, as in PostgreSQL.
  A bound value with too many decimals or digits raises an error on SQLite, where PostgreSQL rounds it.
  Round the value in application code, for example with `decimal.Round(price, 2, MidpointRounding.AwayFromZero)`.
- **Exact results**: `+`, `-`, `*`, `abs`, `round(x, n)`, `sum`, `min`, `max`, comparisons, `ORDER BY`, `GROUP BY`, `DISTINCT`, `COALESCE`, `CASE`, set operations, window functions, defaults, generated columns, `ON CONFLICT DO UPDATE`, and casts between `numeric(p, s)` and integers.
  A result that needs more than 15 digits raises an error on SQLite.
- **Quotients and averages**: PostgreSQL returns more digits than SQLite can hold, so round them directly: `round(a / b, 2)`, `round(avg(price), 2)`, or `(a / b)::numeric(12, 2)`.
  A bare `a / b`, `a % b`, or `avg(price)` is refused.
- **Mixed types**: arithmetic with `double precision` gives `double precision`, as in PostgreSQL.
  Bind a `double` parameter in arithmetic with an explicit cast, such as `price + @p::double precision`.
  Mixing with unscaled `numeric`, and conversion of unscaled `numeric` or `double precision` to `numeric(p, s)`, are refused because those values are approximate.
- **Parameters**: `price = @p`, `price + @p`, and `coalesce(@p, price)` accept an untyped parameter.
  A product needs a type, such as `price * @rate::numeric(5, 4)`, because the scale of the result depends on it.
- **Lists**: in `price in (@p, 2.35)`, bind `decimal` or an integer type.
  A `float` or `double` raises an error on SQLite, because a `float` changes the type of the whole list on PostgreSQL.
- **Text**: casts to `text`, `||`, `concat`, `to_char`, and JSON building are refused, because PostgreSQL keeps trailing zeros (`1.50`).
- **Type changes**: `ALTER COLUMN TYPE` accepts a wider `numeric(p, s)` that keeps every decimal and every integer digit.
- **Reading**: read the column into `decimal`, because an untyped reader returns `double` or `long` on SQLite.

A precision above 15, a scale above the precision, and a negative scale are refused.

## SQLite accepts more

Some invalid or edge-case queries fail on PostgreSQL but succeed on SQLite because SQLite does not enforce the same runtime checks:

- **Integer overflow**: SQLite calculates every integer with 64 bits, so `2147483647 + 1` returns `2147483648` instead of raising an error.
  `smallint` and `integer` column `CHECK` constraints and explicit casts still catch out-of-range values.
- **Floating-point overflow**: `1e308 * 10` gives infinity and `1e-200 * 1e-200` gives `0` instead of an error.
- **Size of a recursive column**: PostgreSQL refuses a recursive query when the first term has the type `numeric(12, 2)` or `varchar(20)` and the recursive term has another size or none, such as `total + 1`.
  Cast the column to the same type in both terms, such as `(total + 1)::numeric(12, 2)`.
- **Ungrouped columns**: SQLite allows selecting non-aggregated columns that are not listed in `GROUP BY` and picks an arbitrary row from each group.
- **Scalar subqueries returning several rows**: SQLite takes the first row instead of raising a cardinality error.
- **Upsert hitting one row twice**: `ON CONFLICT DO UPDATE` updating the same target row twice in one statement succeeds in SQLite and fails in PostgreSQL.
- **Foreign keys to non-unique columns or later-created tables**: SQLite allows declaring foreign keys whose target column is not unique or whose target table is created later (errors surface only when rows are checked).
- **Identity values after explicit inserts**: after inserting an explicit `id = 1`, the next default insert succeeds with `2` on SQLite but fails with unique violation `23505` on PostgreSQL unless the sequence is advanced.
- **Gaps in identity values**: SQLite `AUTOINCREMENT` and PostgreSQL sequences can leave different gaps after rolled-back transactions or failed inserts.
- **Wrongly typed bound values**: binding a .NET value whose type does not match the target column (for example, binding a `bool` to a `text` column) can store a coerced SQLite value (`'1'`) instead of failing or formatting like PostgreSQL.
  A comparison with such a value can find other rows.
  A `float` in a list is one example: `d in (@p, 2.35)` compares with the `real` value of `2.35` on PostgreSQL, so bind `double` instead.
- **`UPDATE ... FROM` with several matches**: when several joined rows match one target row, PostgreSQL does not specify which row it uses, and SQLite can choose another one.
  Make the join match at most one row for each target row.
- **`DateTimeOffset` with a non-zero offset**: `SqliteDatabaseDriver` converts `DateTimeOffset` values to UTC before binding, so the original offset is not preserved.

## Supported and refused constructs

Supported for SQLite:

- `CREATE TABLE [IF NOT EXISTS]`, `DROP TABLE [IF EXISTS]` (multi-table drops reorder children before parents), `ALTER TABLE [IF EXISTS]` (`ADD COLUMN [IF NOT EXISTS]`, `DROP COLUMN [IF EXISTS]`, `DROP CONSTRAINT [IF EXISTS]`, `RENAME TO`, `RENAME COLUMN`, and catalog-backed table rebuilds).
- PostgreSQL default names for unnamed constraints and indexes (`t_pkey`, `t_col_key`, `t_a_b_key`, `t_col_check`, `t_check`, `t_col_fkey`, `t_col_idx`, with collision counters and 63-byte truncation).
  `DROP CONSTRAINT` and `DROP INDEX` by a default name work only when the translator is certain of that name; otherwise they are refused, and you name the constraint or index when you create it.
- Column types: `smallint`/`integer`/`bigint`, `smallserial`/`serial`/`bigserial`, `generated always/by default as identity` (on `PRIMARY KEY` without custom sequence options), `boolean`, `double precision`, `text`/`varchar(n)`, `uuid`, `timestamptz`/`timestamp`/`date`/`time`, `json`/`jsonb`, `bytea`, and `numeric(p, s)`/`decimal(p, s)` up to 15 digits and unscaled `numeric`/`decimal` when `AllowApproximateNumeric` is enabled.
- Constraints: `PRIMARY KEY`, `UNIQUE`, `NOT NULL`, `CHECK` (deterministic expressions), `FOREIGN KEY ... ON DELETE/UPDATE`, `GENERATED ALWAYS AS (...) STORED/VIRTUAL`, `DEFERRABLE` on foreign keys.
- `CREATE [UNIQUE] INDEX [IF NOT EXISTS]` (btree, partial `WHERE`, expression indexes), `DROP INDEX [IF EXISTS]`, `CREATE [OR REPLACE] VIEW` (with explicit column lists, without `SELECT *`), `DROP VIEW [IF EXISTS]`, `COMMENT ON`.
- `SELECT` (emitting PostgreSQL's default column names including `?column?` and `exists`, and propagating column types through `SELECT *` of derived tables and CTEs), `DISTINCT`, `DISTINCT ON (...)` (with matching leading `ORDER BY`), `INSERT` (including partial-column `VALUES`, `DEFAULT` values, `INSERT ... SELECT`, `ON CONFLICT ... DO NOTHING / DO UPDATE`), `UPDATE` (including `FROM`, `SET (a, b) = (1, 2)`, and snapshot-safe `rowid` rewrites when `SET` contains a subquery reading the target table), `DELETE` (including `DELETE ... USING` when `RETURNING` uses only target columns), `RETURNING` (target-table columns), `WITH`, `WITH RECURSIVE` (when column types are known from the non-recursive term and match the recursive term, and the recursive term joins the CTE directly and once), joins (`INNER`, `LEFT`, `RIGHT`, `FULL`, `CROSS`, `NATURAL`, `USING`, parenthesized joins), window functions (`OVER`, named `WINDOW`, `ROWS BETWEEN` frames), scalar/`IN`/`EXISTS` subqueries, row-value comparisons `(a, b) < (@p, @id)`, row-value lists `(a, b) IN ((1, 10), (2, 20))`, `= ANY(@ids)` and `<> ALL(@ids)` in boolean conditions, `UNION [ALL]`/`INTERSECT`/`EXCEPT` (with unified column types), `VALUES ... ORDER BY / LIMIT`, `LIMIT`/`OFFSET`, typed casts (including `date::text`, `@p::text`, and banker's rounding for plain `double precision` to integer), `COALESCE`, `NULLIF`, `GREATEST`/`LEAST`, `STRING_AGG`, `BOOL_AND`/`BOOL_OR`/`EVERY`, `COUNT(*) FILTER (WHERE ...)`, `date_trunc` (on `timestamp`, or on `timestamptz` in UTC), `EXTRACT(...)::int`, `to_char` (`YYYY`, `YYYY-MM`, `YYYY-MM-DD`), calendar month/year and week/day/hour/minute/second `INTERVAL` arithmetic, `date - date`, `date +/- int`, `position`/`strpos`/`starts_with`/`concat_ws`, and JSON `->`/`->>` with constant keys or non-negative integer indexes.

Common refusals and recommended workarounds:

- **`ORDER BY` or range comparisons on `text` without `COLLATE "C"`**: add `COLLATE "C"` to the column or expression, or opt into `AllowBinaryTextOrder = true` if PostgreSQL uses `C` collation.
- **`numeric(p, s)` monetary or fixed-scale columns**: enable `AllowApproximateNumeric` for up to 15 digits, or store minor units as `bigint` (such as cents).
- **`date_trunc` / `extract` / `to_char` on `timestamptz` or `date_trunc` on `date`**: write `col AT TIME ZONE 'UTC'` for `timestamptz`, or `col::timestamp` for `date_trunc` on `date`, and cast `EXTRACT(...)::int`.
- **`= ANY(@ids)` / `<> ALL(@ids)` in a `SELECT` list**: move the membership test into `WHERE`, `ON`, `HAVING`, or `FILTER (WHERE ...)`.
- **`DISTINCT ON` without matching `ORDER BY`**: start `ORDER BY` with the `DISTINCT ON` expressions.
- **`GROUPS` window frames or `RANGE` frames with an offset**: rewrite using `ROWS BETWEEN ...` or write a handwritten SQLite query.
- **PostgreSQL-only features (`CREATE FUNCTION`, `CREATE TRIGGER`, `CREATE TYPE ... AS ENUM`, `PARTITION BY`, RLS policies, `FOR UPDATE SKIP LOCKED`, `pg_advisory_*`, `tsvector`, `GIN`, `inet`, non-`public` schemas)**: skip the file with `options.SkipFile(...)`, skip a single statement with `-- +translate skip sqlite: <reason>`, or write a handwritten SQLite file.

Other explicitly refused constructs for SQLite:

- A table alias used as a value, such as `count(s)` or `select s from seat s`, because SQLite has no whole-row value (use `count(*)` or name one column).
- `numeric`/`decimal` columns and casts, arithmetic and integer comparisons with decimal literals (unless `AllowApproximateNumeric` is enabled), `real`/`float4`, time/timestamp precision modifiers (`timestamptz(0)`, `timestamp(3)`, `time(0)`), `time '24:00'`, `'nan'::float8`/`'infinity'::float8`, casting time/timestamp/timestamptz to `text`, `char(n)`/`bpchar`, array columns, array constructors, data-modifying CTEs, CTE `SEARCH`/`CYCLE`, CTEs that read a table of their own name, `LATERAL` subqueries, comma `FROM` mixed with `RIGHT`/`FULL` joins, `AS alias(col1, col2)` subquery column lists, `CREATE VIEW` with `SELECT *`, `UPDATE ... FROM ... RETURNING *`, `DELETE ... USING ... RETURNING *`, `RETURNING table.*`, `RETURNING` columns that PostgreSQL finds ambiguous between the target and the joined tables, `ORDER BY`/`LIMIT`/`OFFSET` in a recursive query, `DISTINCT`/`GROUP BY`/`HAVING`/window functions in a recursive term, dynamic `LIKE` patterns, trailing unescaped `\` in `LIKE`/`ILIKE`, non-ASCII `ILIKE`/`lower`/`upper` literals, bit shifts (`<<`, `>>`), `round()` of `double precision`, non-integer `%`, `min(boolean)`/`max(boolean)`, negative/dynamic `left()`/`substr()`, regex `substring()`, `||` without a text operand, `||`/`concat()` on non-text/non-integer types, `jsonb` equality and operators (`@>`, `<@`, `?`, `?|`, `?&`, `#-`), JSON literals with duplicate keys or exponents, timestamp subtraction, non-deterministic functions in `CHECK`, `sqlite_` reserved names, names that differ from an existing name only by case (also with `IF EXISTS` and `IF NOT EXISTS`), non-btree indexes (`GIN`, `GIST`, `HASH`, `BRIN`), `INCLUDE` covering columns, `NULLS NOT DISTINCT`, `DROP ... CASCADE`, `NOT VALID`, `NOT ENFORCED`, `MATCH FULL`, `ON DELETE SET NULL (cols)`, `ALTER COLUMN TYPE` other than integer, text/varchar, or `numeric(p, s)` widening, `ALTER COLUMN TYPE ... USING`, locale collations, untyped comparisons/casts/arithmetic, and any unhandled AST field.

## Adding a custom target

Implement `ISqlTranslationTarget` and register it with `options.AddTarget(...)` in `tools/SqlTranslate/Program.cs`:

```csharp
options.AddTarget(new MySqlTranslationTarget());
```

No changes to `Larasharp.Database.Translation` or existing targets are required, and a multi-target run parses each source file only once.

## Native AOT compatibility

`Larasharp.Database.Translation` and `pgsqlparser` 2.1.0 are compatible with IL trimming and Native AOT with zero `IL2xxx`/`IL3xxx` warnings.
Keep the package in its own `tools/SqlTranslate` project so the bundled native `libpg_query` libraries never ship in your published application.
