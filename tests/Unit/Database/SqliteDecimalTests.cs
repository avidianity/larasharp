using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using System.Data.Common;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

/// <summary>Checks that a decimal with at most 15 digits in a REAL column is read back without a change.</summary>
public sealed class SqliteDecimalTests
{
    [Theory]
    [InlineData("2821694863795.44")]
    [InlineData("-1808492181047.6")]
    [InlineData("1234567890.99")]
    [InlineData("-6415667572.2354")]
    [InlineData("0.15")]
    [InlineData("999999999999999")]
    [InlineData("-0.000000000000001")]
    public Task EveryReadReturnsTheStoredDecimal(string text) =>
        VerifyReadsAsync(decimal.Parse(text, CultureInfo.InvariantCulture), TestContext.Current.CancellationToken);

    [Fact]
    public Task TheReaderPassesEveryOtherValueThrough() => VerifyOtherReadsAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task ReaderSupportsColumnSchemaAndAsyncDisposal()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = CreateSource();
        await using var sourceLifetime = source.ConfigureAwait(true);
        var connection = await source.OpenConnectionAsync(ct).ConfigureAwait(true);
        await using var connectionLifetime = connection.ConfigureAwait(true);
        var command = connection.CreateCommand();
        await using var commandLifetime = command.ConfigureAwait(true);
        command.CommandText = "select 1 as id, 'ada' as label;";

        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(true);
        Assert.True(reader.CanGetColumnSchema());
        var schema = reader.GetColumnSchema();
        Assert.Equal(2, schema.Count);
        Assert.Equal("id", schema[0].ColumnName);
        Assert.Equal("label", schema[1].ColumnName);

        await reader.DisposeAsync().ConfigureAwait(true);
        Assert.True(reader.IsClosed);
    }

    [Fact]
    public Task AScalarThatIsNotFiniteOrTooLargeRaisesAnError() => VerifyOverflowAsync(TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(1.1d, "1.1")]
    [InlineData(1.1f, "1.1")]
    [InlineData(7L, "7")]
    [InlineData("2.50", "2.50")]
    public void AValueConvertsToTheShortestDecimal(object value, string expected) =>
        Assert.Equal(expected, DecimalConversion.ToDecimal(value).ToString(CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void AValueThatIsNotFiniteHasNoDecimal(object value) =>
        Assert.Throws<OverflowException>(() => DecimalConversion.ToDecimal(value));

    private static async Task VerifyReadsAsync(decimal expected, CancellationToken ct)
    {
        var source = CreateSource();
        await using var sourceLifetime = source.ConfigureAwait(false);
        var db = new DatabaseConnection("default", new SqliteDatabaseDriver(), source);
        await using var dbLifetime = db.ConfigureAwait(false);
        var query = SqlQuery.Raw($"select cast('{expected.ToString(CultureInfo.InvariantCulture)}' as real) as price, null as missing");

        Assert.Equal(expected, await db.ScalarAsync<decimal>(query, ct).ConfigureAwait(false));
        var row = await db.QuerySingleAsync(
            query,
            static r => (r.GetDecimal(0), r.GetFieldValue<decimal>(0), r.GetFieldValue<decimal?>(0), r.Get<decimal>("price"), r.GetNullable<decimal>("missing")),
            ct).ConfigureAwait(false);
        Assert.Equal((expected, expected, (decimal?)expected, expected, (decimal?)null), row);
    }

    private static async Task VerifyOverflowAsync(CancellationToken ct)
    {
        var source = CreateSource();
        await using var sourceLifetime = source.ConfigureAwait(false);
        var db = new DatabaseConnection("default", new SqliteDatabaseDriver(), source);
        await using var dbLifetime = db.ConfigureAwait(false);
        foreach (var sql in new[] { "select 9e999", "select 1e30" })
            await Assert.ThrowsAsync<OverflowException>(() => db.ScalarAsync<decimal>(SqlQuery.Raw(sql), ct)).ConfigureAwait(false);
    }

    private static async Task VerifyOtherReadsAsync(CancellationToken ct)
    {
        var source = CreateSource();
        await using var sourceLifetime = source.ConfigureAwait(false);
        var connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var connectionLifetime = connection.ConfigureAwait(false);
        var command = connection.CreateCommand();
        await using var commandLifetime = command.ConfigureAwait(false);
        command.CommandText = """
            create temp table samples (n integer, t text, b blob, d real, at text, id text, price text);
            insert into samples values (7, 'text', x'0102', 1.5, '2026-01-02T03:04:05', '0b0e9b1c-6f0f-4a7e-9d6b-0a4f7d5d2c11', '12.50');
            select * from samples;
            """;
        AssertValues(command);

        command.CommandText = "select 1 as n; select 2 as n;";
        var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        Assert.True(await reader.NextResultAsync(ct).ConfigureAwait(false));
        Assert.True(await reader.ReadAsync(ct).ConfigureAwait(false));
        Assert.Equal(2, await reader.GetFieldValueAsync<int>(0, ct).ConfigureAwait(false));
        await reader.CloseAsync().ConfigureAwait(false);
        Assert.True(reader.IsClosed);
    }

    private static void AssertValues(DbCommand command)
    {
        using var reader = command.ExecuteReader();
        Assert.True(reader.HasRows);
        Assert.True(reader.Read());
        Assert.Equal((0, 7, 7, 1), (reader.Depth, reader.FieldCount, reader.VisibleFieldCount, reader.RecordsAffected));
        Assert.Equal(("n", 1, "INTEGER", typeof(long)), (reader.GetName(0), reader.GetOrdinal("t"), reader.GetDataTypeName(0), reader.GetFieldType(0)));
        Assert.Equal((7L, "text"), (reader[0], reader["t"]));
        Assert.Equal((true, (byte)7, (short)7, 7, 7L), (reader.GetBoolean(0), reader.GetByte(0), reader.GetInt16(0), reader.GetInt32(0), reader.GetInt64(0)));
        Assert.Equal((7m, 1.5d, 1.5f, 12.50m), (reader.GetDecimal(0), reader.GetDouble(3), reader.GetFloat(3), reader.GetDecimal(6)));
        Assert.Equal(("text", 't'), (reader.GetString(1), reader.GetFieldValue<string>(1)[0]));
        Assert.Equal('\a', reader.GetChar(0));
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), reader.GetDateTime(4));
        Assert.Equal("0b0e9b1c-6f0f-4a7e-9d6b-0a4f7d5d2c11", reader.GetGuid(5).ToString());

        var bytes = new byte[2];
        var chars = new char[4];
        var values = new object[7];
        Assert.Equal((2L, 4L, 7), (reader.GetBytes(2, 0, bytes, 0, 2), reader.GetChars(1, 0, chars, 0, 4), reader.GetValues(values)));
        Assert.Equal((2, "text", "text"), ((int)bytes[1], new string(chars), (string)values[1]));
        using var stream = reader.GetStream(2);
        using var text = reader.GetTextReader(1);
        Assert.Equal((1, "text"), (stream.ReadByte(), text.ReadToEnd()));
        Assert.Equal(7, reader.GetSchemaTable()!.Rows.Count);
        Assert.NotNull(reader.GetEnumerator());
    }

    private static DbDataSource CreateSource() => new SqliteDatabaseDriver().CreateDataSource(SqliteTestFixture.CreateOptions(":memory:"));
}
