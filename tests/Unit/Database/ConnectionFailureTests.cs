using Larasharp.Framework.Database.Drivers;
using Microsoft.Data.Sqlite;
using Npgsql;
using System.Net.Sockets;
using System.Security.Authentication;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class ConnectionFailureTests
{
    private const string Secret = "db.internal payroll hunter2";

    [Fact]
    public void PostgresNamesTheReasonOfARefusal()
    {
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["28P01"] = "Check DB_USERNAME and DB_PASSWORD.",
            ["28000"] = "the access rules of the server.",
            ["3D000"] = "Check DB_DATABASE.",
            ["42501"] = "The login has no right",
            ["53300"] = "no free connection",
            ["57P01"] = "Try again.",
            ["57P02"] = "Try again.",
            ["57P03"] = "Try again.",
        };
        var driver = new PostgresDatabaseDriver();
        Assert.All(reasons, entry => AssertSafe(entry.Value, driver.DescribeConnectionFailure(Refusal(entry.Key))));
    }

    [Fact]
    public void PostgresNamesTheReasonOfAFailedConnection()
    {
        var driver = new PostgresDatabaseDriver();
        AssertSafe("DB_HOST and DB_PORT", driver.DescribeConnectionFailure(new NpgsqlException(Secret, new SocketException(61))));
        AssertSafe("DB_HOST and DB_PORT", driver.DescribeConnectionFailure(new NpgsqlException(Secret, new TimeoutException(Secret))));
        AssertSafe("DB_HOST and DB_PORT", driver.DescribeConnectionFailure(new SocketException(61)));
        AssertSafe("the certificate of the server", driver.DescribeConnectionFailure(new NpgsqlException(Secret, new AuthenticationException(Secret))));
        AssertSafe("DB_PASSWORD and DB_SSLMODE", driver.DescribeConnectionFailure(new NpgsqlException(Secret)));
    }

    [Fact]
    public void PostgresNamesTheReasonOfTheFirstHostThatHasOne()
    {
        var driver = new PostgresDatabaseDriver();
        AssertSafe("28P01", driver.DescribeConnectionFailure(new NpgsqlException(Secret, Refusal("28P01"))));
        AssertSafe("3D000", driver.DescribeConnectionFailure(
            new NpgsqlException(Secret, new AggregateException(new InvalidOperationException(Secret), Refusal("3D000")))));
    }

    [Theory]
    [InlineData(5, "Another process holds a lock")]
    [InlineData(6, "Another process holds a lock")]
    [InlineData(11, "it is no SQLite database")]
    [InlineData(14, "cannot be opened")]
    [InlineData(26, "it is no SQLite database")]
    public void SqliteNamesTheReason(int code, string expected) =>
        AssertSafe(expected, new SqliteDatabaseDriver().DescribeConnectionFailure(new SqliteException(Secret, code)));

    [Fact]
    public void SqliteSaysHowToCreateAMissingFile() =>
        AssertSafe("Run 'migrate'", new SqliteDatabaseDriver().DescribeConnectionFailure(new FileNotFoundException(Secret)));

    [Fact]
    public void OtherErrorsHaveNoConnectionReason()
    {
        Assert.Null(new PostgresDatabaseDriver().DescribeConnectionFailure(Refusal("23505")));
        Assert.Null(new PostgresDatabaseDriver().DescribeConnectionFailure(new InvalidOperationException(Secret)));
        Assert.Null(new SqliteDatabaseDriver().DescribeConnectionFailure(new SqliteException(Secret, 19)));
        Assert.Null(new SqliteDatabaseDriver().DescribeConnectionFailure(new InvalidOperationException(Secret)));
    }

    private static PostgresException Refusal(string state) => new(Secret, "FATAL", "FATAL", state);

    private static void AssertSafe(string expected, string? reason)
    {
        Assert.NotNull(reason);
        Assert.Contains(expected, reason, StringComparison.Ordinal);
        Assert.All(Secret.Split(' '), word => Assert.DoesNotContain(word, reason, StringComparison.Ordinal));
    }
}
