using System.Reflection;
using System.Text;

namespace Larasharp.Tests.Support.Database;

/// <summary>Has SQL files as embedded resources, so that a test can show them next to the code that uses them.</summary>
internal sealed class SqlAssembly(params (string Name, string Sql)[] files) : Assembly
{
    /// <summary>The start of each resource name, before the driver.</summary>
    internal const string Prefix = "Sample.Sql";

    private readonly Dictionary<string, string> resources = files.ToDictionary(
        static file => $"{Prefix}.{file.Name}.sql", static file => file.Sql, StringComparer.Ordinal);

    public override string[] GetManifestResourceNames() => [.. resources.Keys];

    public override Stream? GetManifestResourceStream(string name) =>
        resources.TryGetValue(name, out var sql) ? new MemoryStream(Encoding.UTF8.GetBytes(sql)) : null;
}
