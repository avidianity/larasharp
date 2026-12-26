namespace Larasharp.Framework.Tenancy.Descriptions;

/// <summary>
/// The first key of a setting writes, and all of them read. So everybody must know the first key of everybody else.
/// A new key therefore first comes as a previous one, and writes only after every cell knows it.
/// </summary>
internal static class KeyRule
{
    /// <summary>The settings for more keys. A key without such a setting is the only one that a process knows.</summary>
    private static readonly Dictionary<string, string> MoreKeys = new(StringComparer.Ordinal)
    {
        ["APP_KEY"] = "APP_PREVIOUS_KEYS",
        ["JWT_SECRET"] = "JWT_PREVIOUS_SECRETS",
        ["OAUTH_PRIVATE_KEY"] = "OAUTH_NEXT_KEY or OAUTH_PREVIOUS_KEYS",
    };

    /// <summary>Finds the settings for which a reader cannot read what a writer writes now.</summary>
    /// <param name="reader">Who reads, for the operator.</param>
    /// <param name="known">The keys of the reader.</param>
    /// <param name="writer">Who writes, for the operator.</param>
    /// <param name="written">The keys of the writer.</param>
    internal static IEnumerable<string> FindProblems(
        string reader, IReadOnlyDictionary<string, IReadOnlyList<string>> known, string writer, IReadOnlyDictionary<string, IReadOnlyList<string>> written) =>
        from setting in written
        where setting.Value.Count > 0 && !Of(known, setting.Key).Contains(setting.Value[0], StringComparer.Ordinal)
        select $"{reader} does not know the key with which {writer} writes for {setting.Key}. {WayOut(setting.Key)}";

    /// <summary>Finds keys that write nothing any more, but with which old data can still be written. Only the operator knows whether something needs them.</summary>
    internal static IEnumerable<string> FindOldKeys(
        string reader, IReadOnlyDictionary<string, IReadOnlyList<string>> known, string writer, IReadOnlyDictionary<string, IReadOnlyList<string>> written) =>
        from setting in written
        let missing = setting.Value.Skip(1).Except(Of(known, setting.Key), StringComparer.Ordinal).Count()
        where missing > 0
        select $"{reader} does not know {missing} of the previous keys that {writer} accepts for {setting.Key}. Go on only when no data, link or token needs {(missing == 1 ? "it" : "them")} any more.";

    private static IReadOnlyList<string> Of(IReadOnlyDictionary<string, IReadOnlyList<string>> keys, string setting) => keys.GetValueOrDefault(setting) ?? [];

    private static string WayOut(string setting) => MoreKeys.TryGetValue(setting, out var more)
        ? $"First add this key there to {more}."
        : $"A process can have only one key for {setting}, so this key cannot change without an interruption. The guide explains it under 'Change a key'.";
}
