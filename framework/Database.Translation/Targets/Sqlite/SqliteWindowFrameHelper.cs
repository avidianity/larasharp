using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL window frame clauses (<c>ROWS BETWEEN ...</c>) into SQLite window frames.</summary>
internal static class SqliteWindowFrameHelper
{
    private const int NonDefault = 0x00001;
    private const int Range = 0x00002;
    private const int Rows = 0x00004;
    private const int Groups = 0x00008;
    private const int Between = 0x00010;
    private const int StartUnboundedPreceding = 0x00020;
    private const int EndUnboundedPreceding = 0x00040;
    private const int StartUnboundedFollowing = 0x00080;
    private const int EndUnboundedFollowing = 0x00100;
    private const int StartCurrentRow = 0x00200;
    private const int EndCurrentRow = 0x00400;
    private const int StartOffsetPreceding = 0x00800;
    private const int EndOffsetPreceding = 0x01000;
    private const int StartOffsetFollowing = 0x02000;
    private const int EndOffsetFollowing = 0x04000;
    private const int ExcludeMask = 0x08000 | 0x10000 | 0x20000;
    private const int AnyOffsetMask = StartOffsetPreceding | EndOffsetPreceding | StartOffsetFollowing | EndOffsetFollowing;

    internal static string? TranslateFrameClause(WindowDef window, SqliteTranslationContext context)
    {
        var opts = window.FrameOptions;
        if ((opts & NonDefault) == 0)
            return null;

        if ((opts & Groups) != 0)
        {
            context.Fail("GROUPS window frame", "PostgreSQL GROUPS window frames are refused in SQLite translation.", "Use ROWS BETWEEN ... or write a handwritten SQLite query.");
            return null;
        }
        if ((opts & ExcludeMask) != 0)
        {
            context.Fail("window frame EXCLUDE", "Window frame EXCLUDE clauses are not supported in SQLite translation.", "Remove the EXCLUDE clause or write a handwritten SQLite query.");
            return null;
        }
        if ((opts & Range) != 0 && (opts & AnyOffsetMask) != 0)
        {
            context.Fail("RANGE window frame with offset", "RANGE window frames with offsets depend on PostgreSQL type-specific interval/numeric semantics.", "Use ROWS BETWEEN ... or write a handwritten SQLite query.");
            return null;
        }

        var mode = (opts & Rows) != 0 ? "ROWS" : "RANGE";
        var start = FormatStartBound(opts, window.StartOffset, context);
        if ((opts & Between) == 0)
            return $"{mode} {start}";
        var end = FormatEndBound(opts, window.EndOffset, context);
        return $"{mode} BETWEEN {start} AND {end}";
    }

    private static string FormatStartBound(int opts, Node? offset, SqliteTranslationContext context)
    {
        if ((opts & StartUnboundedPreceding) != 0)
            return "UNBOUNDED PRECEDING";
        if ((opts & StartCurrentRow) != 0)
            return "CURRENT ROW";
        if ((opts & StartUnboundedFollowing) != 0)
            return "UNBOUNDED FOLLOWING";
        if ((opts & StartOffsetPreceding) != 0)
            return $"{SqliteExpressionTranslator.Translate(offset, context).Sql} PRECEDING";
        if ((opts & StartOffsetFollowing) != 0)
            return $"{SqliteExpressionTranslator.Translate(offset, context).Sql} FOLLOWING";
        context.Fail("window frame start bound", "Unsupported window frame start bound.", "Use UNBOUNDED PRECEDING, CURRENT ROW, or an integer offset.");
        return "UNBOUNDED PRECEDING";
    }

    private static string FormatEndBound(int opts, Node? offset, SqliteTranslationContext context)
    {
        if ((opts & EndUnboundedFollowing) != 0)
            return "UNBOUNDED FOLLOWING";
        if ((opts & EndCurrentRow) != 0)
            return "CURRENT ROW";
        if ((opts & EndUnboundedPreceding) != 0)
            return "UNBOUNDED PRECEDING";
        if ((opts & EndOffsetPreceding) != 0)
            return $"{SqliteExpressionTranslator.Translate(offset, context).Sql} PRECEDING";
        if ((opts & EndOffsetFollowing) != 0)
            return $"{SqliteExpressionTranslator.Translate(offset, context).Sql} FOLLOWING";
        context.Fail("window frame end bound", "Unsupported window frame end bound.", "Use CURRENT ROW, UNBOUNDED FOLLOWING, or an integer offset.");
        return "CURRENT ROW";
    }
}
