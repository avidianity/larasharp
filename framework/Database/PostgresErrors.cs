using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Data.Common;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Larasharp.Framework.Database;

/// <summary>Explains the errors of PostgreSQL without an address, a login or a password.</summary>
internal static class PostgresErrors
{
    /// <summary>Explains a failed statement. Some errors carry details of the connection in their text, so they get no explanation.</summary>
    internal static string? DescribeFailure(Exception error)
    {
        if (error is not PostgresException sql || IsUnsafe(sql.SqlState))
            return null;
        var prefix = sql.Data[MigrationFailure.FailedMigrationKey] is string file
            ? $"Migration '{file}' failed: {sql.SqlState}"
            : $"Database command failed: {sql.SqlState}";
        return sql.SqlState == PostgresErrorCodes.InsufficientPrivilege ? prefix : $"{prefix}: {sql.MessageText}";
    }

    internal static string? DescribeConnectionFailure(Exception error) => error switch
    {
        PostgresException refusal => DescribeRefusal(refusal.SqlState),
        // With several hosts, the driver puts the error of each host inside its own.
        DbException { InnerException: DbException host } => DescribeConnectionFailure(host),
        DbException { InnerException: AggregateException hosts } => hosts.InnerExceptions.Select(DescribeConnectionFailure).FirstOrDefault(static reason => reason is not null),
        DbException { InnerException: AuthenticationException } => "The secure connection to the server failed. Check DB_SSLMODE and the certificate of the server.",
        DbException { InnerException: null } => "The server refused the connection. Check DB_PASSWORD and DB_SSLMODE.",
        // On macOS, the driver reports a connection that the server closed while it opened as a plain socket error.
        DbException or SocketException or TimeoutException => "The server does not answer. Check that it runs, and check DB_HOST and DB_PORT.",
        _ => null,
    };

    private static string? DescribeRefusal(string state) => state switch
    {
        PostgresErrorCodes.InvalidPassword => $"The server refused the login ({state}). Check DB_USERNAME and DB_PASSWORD.",
        PostgresErrorCodes.InvalidAuthorizationSpecification => $"The server refused the login ({state}). Check DB_USERNAME, DB_SSLMODE and the access rules of the server.",
        PostgresErrorCodes.InvalidCatalogName => $"The database does not exist ({state}). Check DB_DATABASE.",
        PostgresErrorCodes.InsufficientPrivilege => $"The login has no right to use the database ({state}). Grant it, or check DB_USERNAME and DB_DATABASE.",
        PostgresErrorCodes.TooManyConnections => $"The server has no free connection ({state}). Close some, or raise its limit.",
        PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown => $"The server starts or stops ({state}). Try again.",
        _ => null,
    };

    private static bool IsUnsafe(string? state) =>
        string.IsNullOrEmpty(state)
        || state == PostgresErrorCodes.ObjectNotInPrerequisiteState
        || (state.Length >= 2 && state[..2] is "08" or "28" or "3D" or "53" or "57");
}
