namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>The kind of each framework package, and the few references that its kind alone would not allow.</summary>
internal static class PackageRules
{
    /// <summary>A new package gets a line here. Every package in <c>framework/</c> must have one.</summary>
    private static readonly Dictionary<string, PackageKind> Kinds = new(StringComparer.Ordinal)
    {
        ["Authentication"] = PackageKind.Core,
        ["Authentication.Jwt"] = PackageKind.Driver,
        ["Authorization"] = PackageKind.Core,
        ["Bootstrap"] = PackageKind.Core,
        ["Broadcasting"] = PackageKind.Core,
        ["Broadcasting.Encryption"] = PackageKind.Driver,
        ["Broadcasting.Pusher"] = PackageKind.Driver,
        ["Broadcasting.Redis"] = PackageKind.Driver,
        ["Cache"] = PackageKind.Core,
        ["Cache.Database"] = PackageKind.Driver,
        ["Cache.Redis"] = PackageKind.Driver,
        ["Configuration"] = PackageKind.Core,
        ["Console"] = PackageKind.Core,
        ["Context"] = PackageKind.Core,
        ["Database"] = PackageKind.Core,
        ["Database.Generators"] = PackageKind.Core,
        ["Database.Postgres"] = PackageKind.Driver,
        ["Database.Sqlite"] = PackageKind.Driver,
        ["Database.Translation"] = PackageKind.Feature,
        ["Encryption"] = PackageKind.Core,
        ["Events"] = PackageKind.Core,
        ["Filesystem"] = PackageKind.Core,
        ["Filesystem.Azure"] = PackageKind.Driver,
        ["Foundation"] = PackageKind.Core,
        ["Foundation.Generators"] = PackageKind.Core,
        ["Hashing"] = PackageKind.Core,
        ["Hashing.Argon2"] = PackageKind.Driver,
        ["Hashing.Bcrypt"] = PackageKind.Driver,
        ["Http"] = PackageKind.Core,
        ["Logging"] = PackageKind.Core,
        ["Mail"] = PackageKind.Core,
        ["Mcp"] = PackageKind.Feature,
        ["Notifications"] = PackageKind.Core,
        ["Notifications.Database"] = PackageKind.Driver,
        ["OAuth"] = PackageKind.Feature,
        ["OpenApi"] = PackageKind.Core,
        ["Pagination"] = PackageKind.Core,
        ["Process"] = PackageKind.Core,
        ["Queue"] = PackageKind.Core,
        ["Queue.Database"] = PackageKind.Driver,
        ["Queue.Redis"] = PackageKind.Driver,
        ["Redis"] = PackageKind.Driver,
        ["Scheduling"] = PackageKind.Core,
        ["Support"] = PackageKind.Core,
        ["Telemetry"] = PackageKind.Driver,
        ["Tenancy"] = PackageKind.Feature,
        ["Tenancy.Cells"] = PackageKind.Feature,
        ["Tenancy.Cells.Control"] = PackageKind.Feature,
        ["Tenancy.Cells.Router"] = PackageKind.Feature,
        ["Testing"] = PackageKind.Feature,
        ["Testing.Runner"] = PackageKind.Feature,
        ["Validation"] = PackageKind.Core,
    };

    /// <summary>
    /// References to a driver package that are right. The signing keys of <c>Authentication.Jwt</c> are part of the tokens of OAuth and of
    /// the cells, and cells support only PostgreSQL.
    /// </summary>
    private static readonly HashSet<(string From, string To)> Drivers =
    [
        ("Broadcasting.Pusher", "Broadcasting.Encryption"),
        ("Broadcasting.Redis", "Redis"),
        ("Cache.Redis", "Redis"),
        ("OAuth", "Authentication.Jwt"),
        ("Queue.Redis", "Redis"),
        ("Tenancy.Cells", "Authentication.Jwt"),
        ("Tenancy.Cells", "Database.Postgres"),
        ("Tenancy.Cells.Control", "Database.Postgres"),
        ("Tenancy.Cells.Router", "Database.Postgres"),
    ];

    /// <summary>The packages that may need a database although not every application has one.</summary>
    private static readonly HashSet<string> DatabaseUsers = new(StringComparer.Ordinal)
    {
        "Bootstrap", "Cache.Database", "Database.Postgres", "Database.Sqlite", "Notifications.Database", "OAuth",
        "Queue.Database", "Tenancy", "Tenancy.Cells", "Tenancy.Cells.Control", "Tenancy.Cells.Router", "Testing",
    };

    internal static bool IsKnown(string package) => Kinds.ContainsKey(package);

    /// <summary>Only the tests of an application use <c>Testing</c>, so no package references it.</summary>
    internal static bool IsAllowed(string from, string to)
    {
        if (!Kinds.TryGetValue(from, out var kind) || !Kinds.TryGetValue(to, out var target))
            return true;
        if (to is "Testing" or "Testing.Runner")
            return false;
        return target switch
        {
            PackageKind.Driver => Drivers.Contains((from, to)),
            PackageKind.Feature => kind == PackageKind.Feature,
            _ => to != "Database" || DatabaseUsers.Contains(from),
        };
    }
}
