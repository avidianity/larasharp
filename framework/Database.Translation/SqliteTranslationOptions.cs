namespace Larasharp.Framework.Database;

/// <summary>Configures opt-in semantic relaxations for the SQLite translation target.</summary>
public sealed class SqliteTranslationOptions
{
    /// <summary>
    /// Allows text ordering and range comparisons (<c>ORDER BY</c>, <c>&lt;</c>, <c>&gt;</c>, <c>MIN</c>, <c>MAX</c>, <c>GREATEST</c>, <c>LEAST</c>)
    /// on text expressions without <c>COLLATE "C"</c>, using SQLite's binary UTF-8 order.
    /// </summary>
    public bool AllowBinaryTextOrder { get; set; }

    /// <summary>
    /// Allows PostgreSQL <c>numeric</c>/<c>decimal</c> columns, casts, and decimal literals using SQLite's approximate IEEE 754 <c>NUMERIC</c> storage.
    /// </summary>
    public bool AllowApproximateNumeric { get; set; }
}
