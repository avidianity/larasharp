using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteRuleComparisonMatrixTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private enum MatrixKind
    {
        Alpha = 1,
        Beta = 2,
    }

    [Fact]
    public async Task RoundTripMatrixMatchesStoredValuesByClrValueAndRequestTextAcrossAllColumnTypes()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "matrix.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE matrix (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                col_int INTEGER,
                col_real REAL,
                col_num NUMERIC,
                col_text TEXT,
                col_blob BLOB,
                col_untyped
            );
            """), Token);

        var checker = new DatabaseRuleChecker(db);
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var utcOffset = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var utcDt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var unspecDt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);
        var dateOnly = new DateOnly(2026, 1, 2);
        var timeOnly = new TimeOnly(10, 0);

        (string Label, object ClrValue, string[] NumericOrAnyRequestTexts, string[] TextColRequestTexts, string[] UniqueOnlyTexts)[] cases =
        [
            ("int", 42, ["42"], ["42"], []),
            ("long", 9876543210L, ["9876543210"], ["9876543210"], []),
            ("bool-true", true, ["true", "TRUE"], ["1"], []),
            ("bool-false", false, ["false", "FALSE"], ["0"], []),
            ("decimal-whole", 5m, ["5", "5.0", "5.00"], ["5.0"], []),
            ("decimal-hundred", 100m, ["100", "100.0"], ["100.0"], []),
            ("decimal-zero", 0m, ["0", "0.0"], ["0.0"], []),
            ("decimal-fraction", 1.10m, ["1.1", "1.10", "1.100"], ["1.1"], []),
            ("double", 2.5d, ["2.5", "2.50"], ["2.5"], []),
            ("guid", guid, [guid.ToString("D"), guid.ToString("D").ToUpperInvariant(), guid.ToString("B")], [guid.ToString("D"), guid.ToString("D").ToUpperInvariant(), guid.ToString("B")], []),
            ("datetimeoffset", utcOffset, ["2026-01-02T03:04:05Z", "2026-01-02T03:04:05.000Z"], ["2026-01-02T03:04:05Z", "2026-01-02T03:04:05.000Z"], ["2026-01-02T03:04:05", "2026-01-02 03:04:05"]),
            ("datetime-utc", utcDt, ["2026-01-02T03:04:05Z", "2026-01-02T03:04:05.000Z"], ["2026-01-02T03:04:05Z", "2026-01-02T03:04:05.000Z"], ["2026-01-02T03:04:05", "2026-01-02 03:04:05"]),
            ("datetime-unspec", unspecDt, ["2026-01-02T03:04:05", "2026-01-02 03:04:05"], ["2026-01-02T03:04:05", "2026-01-02 03:04:05"], []),
            ("dateonly", dateOnly, ["2026-01-02"], ["2026-01-02"], []),
            ("timeonly", timeOnly, ["10:00", "10:00:00"], ["10:00", "10:00:00"], []),
            ("enum", MatrixKind.Beta, ["2"], ["2"], []),
            ("string", "hello-world", ["hello-world"], ["hello-world"], []),
        ];

        string[] columns = ["col_int", "col_real", "col_num", "col_text", "col_blob", "col_untyped"];

        foreach (var (label, clrValue, numericTexts, textColTexts, uniqueOnlyTexts) in cases)
        {
            await db.ExecuteAsync(SqlQuery.Raw("DELETE FROM matrix;"), Token);
            await db.ExecuteAsync($"""
                INSERT INTO matrix (col_int, col_real, col_num, col_text, col_blob, col_untyped)
                VALUES ({clrValue}, {clrValue}, {clrValue}, {clrValue}, {clrValue}, {clrValue})
                """, Token);

            foreach (var col in columns)
            {
                Assert.True(
                    await checker.ExistsAsync(new DatabaseRuleQuery("matrix", col, clrValue), Token),
                    $"CLR value lookup failed for {label} in {col}.");

                var cellType = await db.ScalarAsync<string>(
                    SqlQuery.From($"SELECT typeof({SqlQuery.Identifier(col)}) FROM matrix LIMIT 1"), Token);
                var expectedTexts = cellType == "text" ? textColTexts : numericTexts;
                foreach (var text in expectedTexts)
                {
                    Assert.True(
                        await checker.ExistsAsync(new DatabaseRuleQuery("matrix", col, text), Token),
                        $"Request text '{text}' lookup failed for {label} in {col}.");
                }

                foreach (var text in uniqueOnlyTexts)
                {
                    Assert.False(
                        await checker.ExistsAsync(new DatabaseRuleQuery("matrix", col, text), Token),
                        $"Ambiguous offset-free text '{text}' must not match UTC '{label}' in {col} for exists.");
                    Assert.True(
                        await checker.ExistsAsync(new DatabaseRuleQuery("matrix", col, text) { IsUnique = true }, Token),
                        $"Ambiguous offset-free text '{text}' must fail closed for unique on '{label}' in {col}.");
                }
            }
        }
    }

    [Fact]
    public async Task ExistsDoesNotFalseMatchHexTokenByCaseOrOrdinaryText()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "hex_token.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE records (
                id INTEGER PRIMARY KEY,
                hex_code TEXT NOT NULL,
                stored_guid TEXT NOT NULL,
                blob_guid BLOB NOT NULL,
                label TEXT NOT NULL,
                padded TEXT NOT NULL
            );
            """), Token);

        var lowerHex = new string('a', 16) + new string('b', 16);
        var upperHex = lowerHex.ToUpperInvariant();
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        await db.ExecuteAsync($"""
            INSERT INTO records (id, hex_code, stored_guid, blob_guid, label, padded)
            VALUES ({1}, {upperHex}, {guid}, {guid.ToByteArray()}, {"hello"}, {"0042"})
            """, Token);

        var checker = new DatabaseRuleChecker(db);

        // 32-char hex string in TEXT must NOT match a different-case hex string.
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "hex_code", lowerHex), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "hex_code", upperHex), Token));

        // Stored Guids (TEXT dashed and BLOB) still match Guid values, dashed text, and undashed text.
        foreach (var col in new[] { "stored_guid", "blob_guid" })
        {
            foreach (var candidate in new object[] { guid, guid.ToString("D"), guid.ToString("N"), guid.ToString("B") })
            {
                Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", col, candidate), Token));
            }
        }

        // Ordinary text does not false-match.
        foreach (var (col, val) in new[] { ("padded", "42"), ("label", "true"), ("label", "10:00") })
        {
            Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", col, val), Token));
        }
    }

    [Fact]
    public async Task LargeIntegersAboveDoublePrecisionMatchExactlyAcrossLongDecimalAndText()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "bigints.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE snowflakes (
                id INTEGER PRIMARY KEY,
                owner_id INTEGER NOT NULL,
                tag TEXT NOT NULL
            );
            """), Token);

        long[] targets =
        [
            9_007_199_254_740_993L, // 2^53 + 1
            long.MaxValue,
            long.MinValue,
            1_234_567_890_123_456_789L,
        ];

        foreach (var value in targets)
        {
            await db.ExecuteAsync(SqlQuery.Raw("DELETE FROM snowflakes;"), Token);
            var neighbor = value == long.MaxValue ? value - 1 : value + 1;
            await db.ExecuteAsync($"""
                INSERT INTO snowflakes (id, owner_id, tag) VALUES ({value}, {value}, {"target"}), ({neighbor}, {neighbor}, {"neighbor"})
                """, Token);

            var checker = new DatabaseRuleChecker(db);
            object[] representations = [value, (decimal)value, value.ToString(System.Globalization.CultureInfo.InvariantCulture)];

            foreach (var repr in representations)
            {
                // Unique (IsUnique: true) and Exists (IsUnique: false) match target and do not match missing value.
                Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "id", repr), Token));
                Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "id", repr) { IsUnique = true }, Token));
                // Extra clause matches target only.
                Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "tag", "target", Clauses:
                [
                    new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "owner_id", repr),
                ]), Token));
                Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "tag", "neighbor", Clauses:
                [
                    new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "owner_id", repr),
                ]), Token));
                // Ignore excludes target, leaving neighbor untouched.
                Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "tag", "target", IgnoreValue: repr, IgnoreColumn: "id"), Token));
                Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "tag", "neighbor", IgnoreValue: repr, IgnoreColumn: "id"), Token));
            }
        }

        // 1000 random 60-bit IDs.
        await db.ExecuteAsync(SqlQuery.Raw("DELETE FROM snowflakes;"), Token);
        var ids = new HashSet<long>();
        Span<byte> buf = stackalloc byte[8];
        while (ids.Count < 1000)
        {
            System.Security.Cryptography.RandomNumberGenerator.Fill(buf);
            var raw = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf);
            var id = (1L << 59) | (long)(raw & ((1UL << 59) - 1));
            ids.Add(id);
        }

        await db.TransactionAsync(async _ =>
        {
            foreach (var id in ids)
            {
                await db.ExecuteAsync($"INSERT INTO snowflakes (id, owner_id, tag) VALUES ({id}, {id}, {"bulk"})", Token).ConfigureAwait(false);
            }
        }, cancellationToken: Token);

        var bulkChecker = new DatabaseRuleChecker(db);
        foreach (var id in ids)
        {
            var text = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(await bulkChecker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "id", text), Token));
            var missing = id ^ 1L;
            if (!ids.Contains(missing))
            {
                Assert.False(await bulkChecker.ExistsAsync(new DatabaseRuleQuery("snowflakes", "id", missing.ToString(System.Globalization.CultureInfo.InvariantCulture)), Token));
            }
        }
    }

    [Fact]
    public async Task StringInputOnTextCellsIsExactAndTimestampsWithoutSecondsAndBracedGuidsMatchAndUseIndexSeek()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "rules_b2_n2_n6.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE items (
                id INTEGER PRIMARY KEY,
                code TEXT NOT NULL,
                phone TEXT NOT NULL,
                flag_txt TEXT NOT NULL,
                num_int INTEGER NOT NULL,
                guid_txt TEXT NOT NULL,
                ts_utc TEXT NOT NULL,
                ts_local TEXT NOT NULL
            );
            CREATE INDEX idx_items_code ON items(code);
            CREATE INDEX idx_items_num ON items(num_int);
            CREATE INDEX idx_items_guid ON items(guid_txt);
            CREATE INDEX idx_items_ts_utc ON items(ts_utc);
            """), Token);

        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var utcInstant = new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero);
        var localInstant = new DateTime(2026, 1, 2, 3, 4, 0, DateTimeKind.Unspecified);
        await db.ExecuteAsync($"""
            INSERT INTO items (id, code, phone, flag_txt, num_int, guid_txt, ts_utc, ts_local)
            VALUES ({1}, {"1.1"}, {"15551234"}, {"1"}, {42}, {guid}, {utcInstant}, {localInstant}),
                   ({2}, {"1.10"}, {"+15551234"}, {"true"}, {43}, {Guid.NewGuid()}, {utcInstant.AddHours(1)}, {localInstant.AddHours(1)})
            """, Token);

        var checker = new DatabaseRuleChecker(db);

        // B2: String input against TEXT cells is exact only; ignore never excludes non-equal rows.
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("items", "code", "1.10", IgnoreValue: "1.10", IgnoreColumn: "code"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "code", "1.10", IgnoreValue: "1.1", IgnoreColumn: "code"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("items", "phone", "+15551234", IgnoreValue: "+15551234", IgnoreColumn: "phone"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "phone", "+15551234", IgnoreValue: "15551234", IgnoreColumn: "phone"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("items", "flag_txt", "true", Clauses:
        [
            new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 1),
        ]), Token));

        // B2: Offset-free timestamp on exists, ignore, and extra clauses uses wall-clock only (does not match UTC).
        // On unique (IsUnique: true), offset-free timestamp fails closed and matches both wall-clock and UTC.
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_utc", "2026-01-02T03:04:00"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_utc", "2026-01-02T03:04:00") { IsUnique = true }, Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_local", "2026-01-02T03:04:00"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "id", 1, IgnoreValue: "2026-01-02T03:04:00", IgnoreColumn: "ts_utc"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("items", "id", 1, IgnoreValue: "2026-01-02T03:04:00", IgnoreColumn: "ts_local"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("items", "id", 1, Clauses:
        [
            new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "ts_utc", "2026-01-02T03:04:00"),
        ]), Token));

        // B2: CLR numeric matches canonical text representations (5m finds "5.0", int 5 finds "5.0" and "5").
        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE prices (id INTEGER PRIMARY KEY, amount TEXT NOT NULL);"), Token);
        await db.ExecuteAsync($"INSERT INTO prices (id, amount) VALUES ({1}, {"5.0"}), ({2}, {5m}), ({3}, {"2.5"})", Token);
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 5m, Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 1)]), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 5, Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 1)]), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 5, Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 2)]), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 2.5f, Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 3)]), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 5UL, Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 1)]), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", ulong.MaxValue), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", double.NaN), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 1e30d), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", "5", Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 1)]), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("prices", "amount", 5m, IgnoreValue: 5m, IgnoreColumn: "amount"), Token));

        // Sub-millisecond timestamps, DateTime min/max bounds, and fractional TimeOnly.
        var subMsUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1230);
        var subMsLocal = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified).AddTicks(1230);
        var fracTime = new TimeOnly(10, 20, 30).Add(TimeSpan.FromTicks(1234000));
        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE extras (id INTEGER PRIMARY KEY, ts TEXT NOT NULL, tm TEXT NOT NULL);"), Token);
        await db.ExecuteAsync($"INSERT INTO extras (id, ts, tm) VALUES ({1}, {subMsUtc}, {fracTime}), ({2}, {subMsLocal}, {fracTime})", Token);
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "ts", subMsUtc), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "ts", "2026-01-02T03:04:05.0001230") { IsUnique = true }, Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "tm", fracTime), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "ts", DateTime.MinValue), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "ts", DateTime.MaxValue), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "ts", DateTimeOffset.MinValue), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("extras", "ts", DateTimeOffset.MaxValue), Token));

        // N2: Timestamps without seconds match.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_utc", "2026-01-02T03:04Z"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_utc", "2026-01-02T11:04+08:00"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_local", "2026-01-02T03:04"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "ts_utc", "2026-01-02T03:04") { IsUnique = true }, Token));

        // Braced Guid format {....} matches.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("items", "guid_txt", guid.ToString("B")), Token));

        // N6: EXPLAIN QUERY PLAN uses index seek (SEARCH) and not index/table SCAN.
        DatabaseRuleQuery[] planQueries =
        [
            new("items", "code", "1.10"),
            new("items", "num_int", "42"),
            new("items", "guid_txt", guid.ToString("D")),
            new("items", "ts_utc", "2026-01-02T03:04:00Z"),
        ];

        foreach (var q in planQueries)
        {
            var built = SqliteLookup.Build(DatabaseRuleChecker.ToLookup(q));
            var plan = await db.QueryAsync(
                SqlQuery.From($"EXPLAIN QUERY PLAN {built}"),
                static r => r.GetString(3),
                Token);
            Assert.Contains(plan, static line => line.Contains("SEARCH items USING", StringComparison.Ordinal));
            Assert.DoesNotContain(plan, static line => line.Contains("SCAN items", StringComparison.Ordinal));
        }
    }
}
