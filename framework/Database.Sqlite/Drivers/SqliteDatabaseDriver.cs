using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Data.Sqlite;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Drivers;

/// <summary>SQLite database driver backed by Microsoft.Data.Sqlite.</summary>
public sealed partial class SqliteDatabaseDriver : IDatabaseDriver, IDatabaseServer, ISingleServerOnly
{
    private const int SqliteError = 1;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteCorrupt = 11;
    private const int SqliteCannotOpen = 14;
    private const int SqliteConstraint = 19;
    private const int SqliteMismatch = 20;
    private const int SqliteRange = 25;
    private const int SqliteNotADatabase = 26;
    private const string UtcTimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";
    private const string UnspecifiedTimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffffff";
    private const string TimeFormat = "HH:mm:ss.fffffff";

    private static readonly SqliteMigrationDialect MigrationDialect = new();
    private static readonly ConditionalWeakTable<DbTransaction, SessionContextBox> SessionContexts = new();

    public string Name => SqliteConnectionOptions.DriverName;
    public IDatabaseMigrationDialect Migrations => MigrationDialect;

    /// <inheritdoc />
    public bool IsMissingTable(DbException exception) => MissingTable(exception);

    internal static bool MissingTable(DbException exception) =>
        exception is SqliteException { SqliteErrorCode: SqliteError } && exception.Message.Contains("no such table:", StringComparison.Ordinal);

    /// <inheritdoc />
    public bool FailedStatementAbortsTransaction => false;

    /// <inheritdoc />
    public string DefaultSchema => "main";

    /// <inheritdoc />
    public SqlQuery ListTables => SqlQuery.Raw(
        "select 'main', name from sqlite_schema where type = 'table' and name not like 'sqlite!_%' escape '!' order by 2");

    public string SingleServerReason => "SqliteDatabaseDriver stores the database on one machine or in process memory.";
    public string SingleServerFix => "Set DB_CONNECTION to a shared database driver or register a shared IDatabaseDriver. See docs/modules.md#package-directory.";

    /// <inheritdoc />
    public DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath) => SqliteSettings.Read(env, connection, basePath);

    /// <inheritdoc />
    public bool IsConfigured(SettingsStore store) => (store ?? throw new ArgumentNullException(nameof(store))).Get<SqliteSettings>().IsConfigured;

    /// <inheritdoc />
    public DatabaseConnectionOptions ReadCentralSettings(IServiceProvider services, string connection, string basePath) =>
        services.RequireSettings<SqliteSettings>().ToConnectionOptions(connection, basePath);

    /// <inheritdoc />
    /// <remarks>SQLite runs in the process and sleeps on the calling thread until the lock is free or the busy timeout ends.</remarks>
    public bool BlocksThreads => true;

    /// <inheritdoc />
    public StoreReach ReachOf(DatabaseConnectionOptions options) =>
        SqliteConnectionSettings.Resolve(SqliteConnectionOptions.From(options)).FilePath is null ? StoreReach.Process : StoreReach.Machine;

    /// <inheritdoc />
    public DatabaseConnectionOptions OutsideTransactions(DatabaseConnectionOptions options, string purpose) =>
        SqliteServer.OutsideTransactions(SqliteConnectionOptions.From(options), purpose);

    /// <inheritdoc />
    public DatabaseConnectionOptions ForDatabase(DatabaseConnectionOptions central, DatabaseTarget target) =>
        SqliteServer.ForDatabase(SqliteConnectionOptions.From(central), target);

    /// <inheritdoc />
    public Task CreateIfMissingAsync(DatabaseConnectionOptions central, DatabaseTarget target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SqliteServer.CreateIfMissing(SqliteConnectionOptions.From(central), target);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public bool IsMissingDatabase(Exception exception, string database)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return SqliteServer.IsMissingDatabase(exception, database);
    }

    /// <inheritdoc />
    public string? ColumnProblem(DbColumn column, Type? expected) => SqliteColumns.Problem(column, expected);

    /// <inheritdoc />
    public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) =>
        SqliteLookup.ExistsAsync(connection, lookup, cancellationToken);

    /// <inheritdoc />
    public SqlQuery ReadAsText(string schema, string table) => SqlQuery.From($"select * from {SqlQuery.Qualified(schema, table)}");

    public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        return useReadReplica
            ? throw new InvalidDataException("DB_READ_HOSTS is not supported by the sqlite database driver.")
            : SqliteDataSource.Create(SqliteConnectionOptions.From(options));
    }

    public string FormatParameter(int index)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Parameter index cannot be negative.");
        return $"@p{index}";
    }

    public void BindParameter(DbParameter parameter, int index, object? value)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Parameter index cannot be negative.");
        parameter.ParameterName = FormatParameter(index);
        if (value is SqlParameter typed)
        {
            parameter.Value = NormalizeValue(typed.Value);
            if (typed.DbType is { } dbType)
                parameter.DbType = dbType;
            return;
        }
        parameter.Value = NormalizeValue(value);
    }

    public string QuoteIdentifier(string identifier) => SqlQuery.QuoteDoubleQuotedIdentifier(identifier);

    public bool IsTransientFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException sqlite && sqlite.SqliteErrorCode is SqliteBusy or SqliteLocked)
                return true;
        }
        return false;
    }

    public Task ApplySessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        DatabaseSessionContext? context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        cancellationToken.ThrowIfCancellationRequested();
        if (context is null)
        {
            SessionContexts.Remove(transaction);
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(context.Actor);
            ArgumentException.ThrowIfNullOrWhiteSpace(context.RequestId);
            SessionContexts.AddOrUpdate(transaction, new SessionContextBox(context));
        }
        return Task.CompletedTask;
    }

    public Task<DatabaseSessionContext?> ReadSessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetSessionContext(transaction));
    }

    /// <summary>Returns the session context attached to an active SQLite transaction, if any.</summary>
    public static DatabaseSessionContext? GetSessionContext(DbTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return SessionContexts.TryGetValue(transaction, out var box) ? box.Context : null;
    }

    /// <inheritdoc />
    public string? DescribeFailure(Exception exception, DatabaseConnectionOptions? connection = null) =>
        DescribeError(exception, connection is null ? null : ResolveKnownFilePath(connection));

    /// <inheritdoc />
    public string? DescribeConnectionFailure(Exception exception) => exception switch
    {
        FileNotFoundException => "The database file does not exist. Run 'migrate' to create it, or check DB_DATABASE.",
        SqliteException error => DescribeRefusal(error.SqliteErrorCode),
        _ => null,
    };

    internal static string? DescribeRefusal(int code) => code switch
    {
        SqliteBusy or SqliteLocked => "Another process holds a lock on the database file. Try again.",
        SqliteCannotOpen => "The database file cannot be opened. Check DB_DATABASE and the rights on the file and its folder.",
        SqliteCorrupt or SqliteNotADatabase => "The database file is damaged, or it is no SQLite database. Check DB_DATABASE.",
        _ => null,
    };

    internal static string? ResolveKnownFilePath(DatabaseConnectionOptions options)
    {
        try
        {
            return SqliteConnectionSettings.Resolve(SqliteConnectionOptions.From(options)).FilePath;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal static string? DescribeError(Exception error, string? knownDatabasePath = null)
    {
        if (error is not SqliteException sqlite)
            return null;
        if (sqlite.SqliteErrorCode is not (SqliteError or SqliteConstraint or SqliteMismatch or SqliteRange))
            return null;
        var prefix = sqlite.Data[MigrationRunner.FailedMigrationKey] is string file
            ? $"Migration '{file}' failed"
            : "Database command failed";
        var message = sqlite.Message;
        if (string.IsNullOrWhiteSpace(message))
            return $"{prefix}: SQLite Error {sqlite.SqliteErrorCode}.";
        var path = knownDatabasePath ?? sqlite.Data[SqliteDataSource.DatabasePathKey] as string;
        var sanitized = RedactPaths(message, path);
        return $"{prefix}: {sanitized}";
    }

    internal static string RedactPaths(string text, string? knownPath = null)
    {
        var result = text;
        if (!string.IsNullOrWhiteSpace(knownPath))
        {
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            result = result.Replace(knownPath, "<path>", comparison);
            if (knownPath.Contains('\\', StringComparison.Ordinal))
                result = result.Replace(knownPath.Replace('\\', '/'), "<path>", comparison);
        }
        result = QuotedPathPattern().Replace(result, "<path>");
        return PathLikePattern().Replace(result, "<path>");
    }

    [GeneratedRegex(
        @"(?<=(?<!')')(?:[A-Za-z][A-Za-z0-9+.-]*://(?:[^']|'')+|[A-Za-z]:[\\/](?:[^']|'')+|\\\\[^\\\s']+\\(?:[^']|'')+|/[A-Za-z0-9._-](?:[^']|'')*)(?='(?!'))|(?<='')(?:[A-Za-z][A-Za-z0-9+.-]*://[^']+|[A-Za-z]:[\\/][^']+|\\\\[^\\\s']+\\[^']+|/[A-Za-z0-9._-][^']*)(?='')|(?<=(?<!"")"")(?:[A-Za-z][A-Za-z0-9+.-]*://(?:[^""]|"""")+|[A-Za-z]:[\\/](?:[^""]|"""")+|\\\\[^\\\s""]+\\(?:[^""]|"""")+|/[A-Za-z0-9._-](?:[^""]|"""")*)(?=""(?!""))",
        RegexOptions.CultureInvariant)]
    private static partial Regex QuotedPathPattern();

    [GeneratedRegex(
        @"[A-Za-z][A-Za-z0-9+.-]*://[^\s'""()]+|[A-Za-z]:[\\/][^\s'""()]*|\\\\[^\\\s'""()]+\\[^\s'""()]*|(?<![A-Za-z0-9_])/[A-Za-z0-9._-]+(?:/[A-Za-z0-9._%/-]*)*",
        RegexOptions.CultureInvariant)]
    private static partial Regex PathLikePattern();

    private static object NormalizeValue(object? value)
    {
        if (value is null)
            return DBNull.Value;
        if (value is Guid guid)
            return guid.ToString("D");
        if (value is Ulid ulid)
            return ulid.ToString();
        return NormalizeExtendedValue(value);
    }

    private static object NormalizeExtendedValue(object value)
    {
        if (SqliteArrayParameterEncoder.TryEncode(value, out var json))
            return json;

        return value switch
        {
            ulong unsignedLong => NormalizeUInt64(unsignedLong),
            Enum enumValue => NormalizeValue(Convert.ChangeType(enumValue, Enum.GetUnderlyingType(enumValue.GetType()), CultureInfo.InvariantCulture)),
            DateTimeOffset dto => TruncateToMicroseconds(dto.ToUniversalTime()).ToString(UtcTimestampFormat, CultureInfo.InvariantCulture),
            DateTime dt => FormatDateTime(dt),
            TimeOnly time => new TimeOnly(TruncateTicks(time.Ticks)).ToString(TimeFormat, CultureInfo.InvariantCulture),
            TimeSpan span when span >= TimeSpan.Zero && span < TimeSpan.FromDays(1) =>
                new TimeOnly(TruncateTicks(span.Ticks)).ToString(TimeFormat, CultureInfo.InvariantCulture),
            _ => value,
        };
    }

    private static long TruncateTicks(long ticks) => ticks - (ticks % 10);

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(TruncateTicks(value.Ticks), value.Offset);

    private static DateTime TruncateToMicroseconds(DateTime value) =>
        new(TruncateTicks(value.Ticks), value.Kind);

    private static long NormalizeUInt64(ulong value)
    {
        if (value > long.MaxValue)
        {
            throw new OverflowException(
                $"SQLite stores signed 64-bit integers and cannot bind ulong value {value.ToString(CultureInfo.InvariantCulture)} above Int64.MaxValue ({long.MaxValue.ToString(CultureInfo.InvariantCulture)}).");
        }
        return (long)value;
    }

    private static string FormatDateTime(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => TruncateToMicroseconds(value).ToString(UtcTimestampFormat, CultureInfo.InvariantCulture),
            DateTimeKind.Local => TruncateToMicroseconds(value.ToUniversalTime()).ToString(UtcTimestampFormat, CultureInfo.InvariantCulture),
            _ => TruncateToMicroseconds(value).ToString(UnspecifiedTimestampFormat, CultureInfo.InvariantCulture),
        };

    private sealed class SessionContextBox(DatabaseSessionContext context)
    {
        public DatabaseSessionContext Context { get; } = context;
    }
}
