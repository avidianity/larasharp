namespace Larasharp.Framework.Database.Contracts;

/// <summary>Translates parsed PostgreSQL SQL files into a specific target dialect.</summary>
public interface ISqlTranslationTarget
{
    /// <summary>Gets the normalized driver folder name for this target (for example, <c>sqlite</c>).</summary>
    string Name { get; }

    /// <summary>
    /// Returns why this target leaves out a migration that Larasharp itself ships, or <see langword="null"/> for each other file. The answer
    /// depends on the statements of the file, so an application's own file with the same name is not left out.
    /// </summary>
    string? ExplainFrameworkSkip(ParsedSqlFile file) => null;

    /// <summary>Translates a single parsed SQL file into this target dialect.</summary>
    SqlTargetOutput Translate(ParsedSqlFile file);

    /// <summary>Translates an ordered batch of parsed SQL files into this target dialect.</summary>
    IReadOnlyList<SqlTargetOutput> TranslateAll(IReadOnlyList<ParsedSqlFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var results = new List<SqlTargetOutput>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            if (!files[i].IsHandwritten)
                results.Add(Translate(files[i]));
        }
        return results;
    }
}
