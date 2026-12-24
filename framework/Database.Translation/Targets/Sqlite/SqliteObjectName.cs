namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// The PostgreSQL name of a constraint or index. A name is certain when the statement gives it, or when the default name rule has
/// only one possible answer. Statements that depend on an uncertain name are refused.
/// </summary>
internal sealed record SqliteObjectName(string Value, bool IsCertain, string Prefix = "", string? Label = null)
{
    internal static SqliteObjectName Certain(string value) => new(value, IsCertain: true);

    internal bool IsExactly(string name) => IsCertain && string.Equals(Value, name, StringComparison.Ordinal);

    /// <summary>Whether PostgreSQL could have given this name to the object, although the translator cannot know it.</summary>
    internal bool IsPossibly(string name)
    {
        if (IsCertain)
            return false;
        if (string.Equals(Value, name, StringComparison.Ordinal))
            return true;
        return Label is not null
            && name.StartsWith(Prefix, StringComparison.Ordinal)
            && name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').EndsWith("_" + Label, StringComparison.Ordinal);
    }
}
