using System.Text.RegularExpressions;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Finds the names of drivers in text, and knows which package owns each name.</summary>
internal static partial class DriverNames
{
    /// <summary>The databases that have SQL files. The folder of the files has this name.</summary>
    internal static readonly string[] Databases = ["pgsql", "sqlite"];

    private static readonly string[] Postgres =
        ["Cache.Postgres", "Database.Postgres", "Database.Translation", "Queue.Postgres", "Tenancy.Cells", "Tenancy.Cells.Control", "Tenancy.Cells.Router"];

    /// <summary>Names that mean a driver wherever they appear. The owners include packages that the cleanup still has to create.</summary>
    private static readonly Dictionary<string, string[]> Products = new(StringComparer.OrdinalIgnoreCase)
    {
        ["argon"] = ["Hashing.Argon2"],
        ["argon2i"] = ["Hashing.Argon2"],
        ["argon2id"] = ["Hashing.Argon2"],
        ["azure"] = ["Filesystem.Azure"],
        ["bcrypt"] = ["Hashing.Bcrypt"],
        ["npgsql"] = Postgres,
        ["pgsql"] = Postgres,
        ["postgres"] = Postgres,
        ["postgresql"] = Postgres,
        ["pusher"] = ["Broadcasting.Pusher"],
        ["redis"] = ["Broadcasting.Redis", "Cache.Redis", "Queue.Redis", "Redis"],
        ["reverb"] = ["Broadcasting.Pusher"],
        ["sendgrid"] = ["Mail"],
        ["slack"] = ["Logging", "Notifications"],
        ["smtp"] = ["Mail"],
        ["sqlite"] = ["Database.Sqlite", "Database.Translation"],
    };

    /// <summary>Returns the driver names in a text that the package does not own, once for each time they appear.</summary>
    internal static IEnumerable<string> FindForeign(string package, string text) => Words().Matches(ProtocolEvents().Replace(text, ""))
        .SelectMany(static match => Products.Where(product => product.Key.Equals(match.Value, StringComparison.OrdinalIgnoreCase)))
        .Where(product => !product.Value.Contains(package, StringComparer.Ordinal))
        .Select(static product => product.Key);

    /// <summary>A word next to an underscore does not count, so the setting <c>REDIS_CONNECTION</c> is no driver name here.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Za-z][A-Za-z0-9]*(?![A-Za-z0-9_])", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    /// <summary>The own WebSocket server speaks the protocol of Pusher, so the names of these events are not the name of a driver.</summary>
    [GeneratedRegex(@"\bpusher(_internal)?:\w+", RegexOptions.CultureInvariant)]
    private static partial Regex ProtocolEvents();
}
