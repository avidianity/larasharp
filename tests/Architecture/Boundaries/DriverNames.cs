using System.Text.RegularExpressions;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Finds the names of drivers in text, and knows which package owns each name.</summary>
internal static partial class DriverNames
{
    /// <summary>The table for the error "needs the package", which no code branches on. It may name every driver and its setting.</summary>
    internal const string PackageTable = "framework/Configuration/DriverPackages.cs";

    /// <summary>The databases that have SQL files. The folder of the files has this name.</summary>
    internal static readonly string[] Databases = ["pgsql", "sqlite"];

    private static readonly string[] Postgres =
        ["Cache.Postgres", "Database.Postgres", "Database.Translation", "Queue.Postgres", "Tenancy.Cells", "Tenancy.Cells.Control", "Tenancy.Cells.Router"];

    /// <summary>Names that mean a driver wherever they appear. The owners include packages that the cleanup still has to create.</summary>
    private static readonly Dictionary<string, string[]> Products = new(StringComparer.OrdinalIgnoreCase)
    {
        ["argon"] = ["Hashing.Argon2"],
        ["argon2"] = ["Hashing.Argon2"],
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
        ["rediss"] = ["Broadcasting.Redis", "Cache.Redis", "Queue.Redis", "Redis"],
        ["reverb"] = ["Broadcasting.Pusher"],
        ["sendgrid"] = ["Mail"],
        ["slack"] = ["Logging", "Notifications"],
        ["smtp"] = ["Mail"],
        ["sqlite"] = ["Database.Sqlite", "Database.Translation"],
    };

    /// <summary>
    /// The longest name comes first, so <c>argon2id</c> is not found as <c>argon2</c>. A small letter after a name continues the word, so
    /// <c>RedisServer</c> has <c>redis</c> and not <c>rediss</c>.
    /// </summary>
    private static readonly Regex Names = new($"({string.Join('|', Products.Keys.OrderByDescending(static name => name.Length))})(?-i:(?![a-z]))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// Returns the driver names in a text or an identifier that the package does not own, once for each time they appear. A name may be
    /// one word of a longer one, as in <c>RedisCache</c> and <c>redis_cluster</c>.
    /// </summary>
    internal static IEnumerable<string> FindForeign(string package, string text)
    {
        var words = NoNames().Replace(text, " ");
        return Names.Matches(words).Where(match => StartsWord(words, match) && !IsProse(words, match))
            .Select(static match => Products.Keys.First(name => name.Equals(match.Value, StringComparison.OrdinalIgnoreCase))).Where(name => !Products[name].Contains(package, StringComparer.Ordinal));
    }

    /// <summary>A word starts where the letters start, and in camel case with a capital letter.</summary>
    private static bool StartsWord(string text, Match match) =>
        match.Index == 0 || !char.IsAsciiLetter(text[match.Index - 1]) || char.IsAsciiLetterUpper(match.Value[0]);

    /// <summary>In a sentence, slack is also an ordinary word.</summary>
    private static bool IsProse(string text, Match match) => match.Value == "slack" && text.Contains(' ', StringComparison.Ordinal);

    /// <summary>
    /// The names of settings, such as <c>REDIS_CONNECTION</c>, which have their own rule, and the events of the Pusher protocol, which the
    /// own WebSocket server speaks.
    /// </summary>
    [GeneratedRegex(@"\b[A-Z][A-Z0-9]*(_[A-Z0-9]*)+|\bpusher(_internal\b|(_internal)?:\w+)", RegexOptions.CultureInvariant)]
    private static partial Regex NoNames();
}
