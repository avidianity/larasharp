namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Finds what stops a copy to another server.</summary>
internal static class ServerInspection
{
    /// <summary>Adds the reasons to a list, and returns the warnings.</summary>
    internal static async Task<IReadOnlyList<string>> RunAsync(
        MoveServers servers,
        DatabaseTools tools,
        DatabaseState state,
        DatabaseFacts facts,
        ServerSession inside,
        List<string> reasons,
        CancellationToken cancellationToken)
    {
        var (from, to) = (servers.Source.Server.Version, servers.Target.Server.Version);
        if (to < from)
            reasons.Add($"it needs PostgreSQL {from} or later, but the other server runs {to}");
        else
            reasons.AddRange(await tools.CheckVersionsAsync(from, to, cancellationToken).ConfigureAwait(false));
        reasons.AddRange(await FindExtensionReasonsAsync(servers, inside, cancellationToken).ConfigureAwait(false));
        if (tools.FreeSpace is var free && free < facts.Size)
        {
            reasons.Add(
                $"the dump needs up to {facts.Size} bytes, but the folder '{tools.DumpRoot}' has only {free} free; " +
                $"make space, or set {DatabaseTools.DumpFolderSetting} to another folder");
        }

        var versions = await servers.Target.ListAsync(
            "copy_locale", cancellationToken, ("provider", facts.Provider), ("locale", facts.Locale)).ConfigureAwait(false);
        List<string> warnings = [];
        if (versions.Count == 0)
            reasons.Add($"the other server does not have the sort order '{facts.Locale}' ({state.Locale})");
        else if (!versions.Contains(facts.SortVersion ?? "", StringComparer.Ordinal))
            warnings.Add($"The other server has version {versions[0]} of the sort order '{facts.Locale}' instead of {facts.SortVersion}. The order of texts can change a little.");
        foreach (var name in await servers.Target.ListAsync("copy_missing_locales", cancellationToken, ("names", DatabaseLocale.SystemNamesOf(state.Locale))).ConfigureAwait(false))
            reasons.Add($"the operating system of the other server does not have the locale '{name}', which this database uses for lc_collate or lc_ctype");
        if (await inside.ListAsync("copy_calculated_views", cancellationToken).ConfigureAwait(false) is [_, ..] views)
            warnings.Add($"The copy calculates these materialized views again, and the check fails when their rows are out of date. Refresh them first: {string.Join(", ", views)}.");
        return warnings;
    }

    private static async Task<List<string>> FindExtensionReasonsAsync(MoveServers servers, ServerSession inside, CancellationToken cancellationToken)
    {
        var needed = await inside.Sql.ListAsync(
            "copy_extension_versions", static reader => (Name: reader.GetString(0), Version: reader.GetString(1), Newest: reader.GetString(2)), cancellationToken).ConfigureAwait(false);
        var available = (await servers.Target.Sql.ListAsync(
            "copy_available_extensions",
            static reader => (Name: reader.GetString(0), Version: reader.GetString(1), IsTrusted: reader.GetBoolean(2)),
            cancellationToken,
            ("names", needed.Select(static extension => extension.Name).ToArray())).ConfigureAwait(false)).ToDictionary(static extension => extension.Name);
        List<string> reasons = [];
        foreach (var (name, version, newest) in needed)
        {
            if (!available.TryGetValue(name, out var found))
                reasons.Add($"the other server does not have the extension \"{name}\"");
            else if (found.Version != version)
            {
                reasons.Add(
                    $"the extension \"{name}\" has version {version}, but the other server installs {found.Version}; " +
                    (newest == found.Version
                        ? $"run in this database: alter extension {ServerSession.Quote(name)} update;"
                        : $"install the package with version {version} on the other server, or this database cannot move there"));
            }
            else if (!found.IsTrusted)
                reasons.Add($"only an administrator can install the extension \"{name}\" on the other server, so this database cannot move there");
        }

        return reasons;
    }
}
