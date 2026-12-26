using Npgsql;
using Xunit;
using static Larasharp.Tests.Integration.Tenancy.Cells.Control.MigrationSteps;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Creates indexes that the check refuses, and shows that the old version then really cannot write a row.</summary>
public sealed class RefusedIndexTests
{
    private const string Logs = "create table logs (id int, flags bit(4)[], prices money[], bits varbit[], vectors tsvector[], queries tsquery[], doc text, raw bytea, day date, days date[])";
    private const string InvalidEscape = "22025";
    private const string Late = "300000-01-01";

    private static readonly (string Index, string Columns, string Values, string State)[] Indexes =
    [
        ("using hash ((nullif(flags, '{}')))", "flags", "array['1010'::bit(4)]", PostgresErrorCodes.UndefinedFunction),
        ("using hash ((nullif(prices, '{}')))", "prices", "'{1}'", PostgresErrorCodes.UndefinedFunction),
        ("using hash ((nullif(bits, '{}')))", "bits", "'{1}'", PostgresErrorCodes.UndefinedFunction),
        ("using hash ((nullif(vectors, '{}')))", "vectors", "'{a}'", PostgresErrorCodes.UndefinedFunction),
        ("using hash ((nullif(queries, '{}')))", "queries", "'{a}'", PostgresErrorCodes.UndefinedFunction),
        (@"(id) where doc like '%\a'::varchar(2)", "doc", "'abc'", InvalidEscape),
        (@"(id) where doc like '%\a'::char(2)::text", "doc", "'abc'", InvalidEscape),
        (@"(id) where doc like '%\ '::bpchar::text", "doc", "'abc'", InvalidEscape),
        (@"(id) where doc like any (array['%\a']::varchar(2)[])", "doc", "'abc'", InvalidEscape),
        (@"(id) where doc like any ('{""%\\""}')", "doc", "'abc'", InvalidEscape),
        (@"(id) where doc like any (array['{""%\\""}'::text[]])", "doc", "'abc'", InvalidEscape),
        (@"(id) where raw like '\x255c'", "raw", "'abc'", InvalidEscape),
        (@"(id) where raw like '%\134'", "raw", "'abc'", InvalidEscape),
        ("(coalesce(day, '2020-01-01'::timestamp))", "day", $"'{Late}'", PostgresErrorCodes.DatetimeFieldOverflow),
        ("(coalesce(days, '{}'::timestamp[]))", "days", $"'{{{Late}}}'", PostgresErrorCodes.DatetimeFieldOverflow),
    ];

    [DatabaseFact]
    public Task ARefusedIndexStopsTheOldVersion() => RunAsync(async (folder, database) =>
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await AssertEachAsync(Indexes, async item =>
        {
            await ExecuteAsync(database, $"drop table if exists logs; {Logs}").ConfigureAwait(true);
            var insert = $"insert into logs ({item.Columns}) values ({item.Values})";
            await ExecuteAsync(database, insert).ConfigureAwait(true);
            // A deleted row can still reach the build of the index, and then the migration itself fails.
            await ExecuteAsync(database, "truncate logs").ConfigureAwait(true);
            if ((await CheckAsync(folder, database, ("2", Alone($"create index concurrently i on logs {item.Index};"))).ConfigureAwait(true)).Count != 1)
                return "the check accepts it";

            await ExecuteAsync(database, $"create index i on logs {item.Index}").ConfigureAwait(true);
            var failure = await Record.ExceptionAsync(() => ExecuteAsync(database, insert)).ConfigureAwait(true);
            return failure is PostgresException { SqlState: var state } && state == item.State ? null : $"the insert gives {failure?.Message ?? "no error"}";
        }).ConfigureAwait(true);
    });
}
