namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Says which packages may use which NuGet package.</summary>
internal static class LibraryRules
{
    /// <summary>
    /// Libraries that only an opt-in package may bring into an application. A name covers everything that starts with it. The owners
    /// include packages that the cleanup still has to create.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> OptIn = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Azure."] = ["Filesystem.Azure"],
        ["BCrypt."] = ["Hashing.Bcrypt"],
        ["BouncyCastle."] = ["Broadcasting.Encryption", "Broadcasting.Pusher"],
        ["Isopoh."] = ["Hashing.Argon2"],
        ["Microsoft.Build.Framework"] = ["Testing.Runner"],
        ["Microsoft.Data.Sqlite"] = ["Database.Sqlite", "Testing.Runner"],
        ["Microsoft.Testing.Platform"] = ["Testing.Runner"],
        ["Mono.Cecil"] = ["Testing.Runner"],
        ["Npgsql"] = ["Database.Postgres", "Tenancy.Cells", "Tenancy.Cells.Control", "Tenancy.Cells.Router"],
        ["OpenTelemetry"] = ["Telemetry"],
        ["StackExchange.Redis"] = ["Broadcasting.Redis", "Cache.Redis", "Queue.Redis", "Redis"],
        ["Yarp."] = ["Tenancy.Cells.Router"],
        ["pgsqlparser"] = ["Database.Translation", "Tenancy.Cells.Control"],
        ["xunit.v3.extensibility.core"] = ["Testing.Runner"],
    };

    /// <summary>Libraries that stand for no choice of a product. The packages that name them bring them to everyone above.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Shared = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["FluentValidation"] = ["Mcp", "OpenApi", "Validation"],
        ["Microsoft.AspNetCore.OpenApi"] = ["OpenApi"],
        ["Microsoft.CodeAnalysis.CSharp"] = ["Database.Generators", "Foundation.Generators", "Testing.Runner"],
        ["Microsoft.OpenApi"] = ["OpenApi"],
        ["ModelContextProtocol.AspNetCore"] = ["Mcp"],
        ["Toon.Format"] = ["Http"],
        ["dotenv.net"] = ["Configuration"],
    };

    internal static string? FindOptIn(string library) =>
        OptIn.Keys.FirstOrDefault(name => library.StartsWith(name, StringComparison.OrdinalIgnoreCase));
}
