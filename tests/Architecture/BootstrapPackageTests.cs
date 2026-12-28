using System.Text.Json;
using Larasharp.Tests.Architecture.Boundaries;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class BootstrapPackageTests
{
    [Fact]
    public void BootstrapDoesNotBringDriverLibraries()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.Root, "framework", "Bootstrap", "packages.lock.json")));
        string[] forbidden = ["Npgsql", "StackExchange.Redis", "Azure.", "Microsoft.Data.Sqlite", "BouncyCastle", "BCrypt", "Isopoh.Cryptography.Argon2", "OpenTelemetry"];
        foreach (var target in file.RootElement.GetProperty("dependencies").EnumerateObject())
            foreach (var package in target.Value.EnumerateObject())
                Assert.DoesNotContain(forbidden, prefix => package.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
