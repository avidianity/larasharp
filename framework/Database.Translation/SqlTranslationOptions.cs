using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>Configures targets, source driver, base path, and whole-file skips for <see cref="SqlTranslation.RunAsync"/>.</summary>
public sealed class SqlTranslationOptions
{
    private readonly List<ISqlTranslationTarget> targets = [];
    private readonly List<SkippedSqlFile> skippedFiles = [];

    /// <summary>Gets or sets the default source driver folder name (defaults to <c>pgsql</c>).</summary>
    public string SourceDriver { get; set; } = "pgsql";

    /// <summary>Gets or sets an optional repository root path override (defaults to the current directory).</summary>
    public string? BasePath { get; set; }

    /// <summary>Gets the registered translation targets.</summary>
    public IReadOnlyList<ISqlTranslationTarget> Targets => targets;

    /// <summary>Gets the configured whole-file skip entries.</summary>
    public IReadOnlyList<SkippedSqlFile> SkippedFiles => skippedFiles;

    /// <summary>Registers a translation target dialect.</summary>
    public SqlTranslationOptions AddTarget(ISqlTranslationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        targets.Add(target);
        return this;
    }

    /// <summary>Skips translating a whole source file for a specific target without modifying the source file's checksum.</summary>
    public SqlTranslationOptions SkipFile(string target, string fileName, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        skippedFiles.Add(new SkippedSqlFile(target.Trim(), fileName.Trim(), reason.Trim()));
        return this;
    }
}
