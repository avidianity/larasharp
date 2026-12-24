namespace Larasharp.Framework.Database;

/// <summary>Configures default source and target dialects for <c>sql:translate</c>.</summary>
public sealed class SqlTranslationOptions
{
    /// <summary>Gets or sets the default source driver folder name (defaults to <c>pgsql</c>).</summary>
    public string SourceDriver { get; set; } = "pgsql";

    /// <summary>Gets the default target driver folder names used when <c>--to</c> is omitted.</summary>
    public IList<string> Targets { get; } = [];

    /// <summary>Gets or sets an optional application root path override.</summary>
    public string? BasePath { get; set; }

    /// <summary>Gets the SQLite target translation options.</summary>
    public SqliteTranslationOptions Sqlite { get; } = new();
}
