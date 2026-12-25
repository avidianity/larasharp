using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Checks that a rule forbids something that exists. A wrong name can never match, so the rule would prove nothing.</summary>
internal static class ForbiddenNames
{
    /// <summary>Packages of a branch that is not merged yet. Delete a line as soon as its package is there.</summary>
    private static readonly string[] Coming = ["Larasharp.Tenancy.Cells.Control", "Larasharp.Tenancy.Cells.Router", "Yarp.ReverseProxy"];

    private static readonly Lazy<HashSet<string>> Real = new(static () =>
    [
        .. FrameworkPackage.All.Values.Select(static package => package.Property("AssemblyName") ?? Path.GetFileNameWithoutExtension(package.ProjectPath)),
        .. FrameworkPackage.All.Keys.SelectMany(ReadLibraries),
    ]);

    /// <summary>Accepts the name of a framework assembly or of a NuGet package, or the start of one with a star behind it.</summary>
    internal static void AssertReal(params string[] forbidden)
    {
        Assert.All(forbidden, static name => Assert.True(Exists(name) || Coming.Contains(name, StringComparer.Ordinal),
            $"'{name}' is no framework assembly and no NuGet package of the framework, so forbidding it proves nothing. Use the real name."));
        Assert.All(Coming, static name => Assert.False(Exists(name),
            $"The package '{name}' exists now. Delete it from the list Coming in tests/Architecture/Boundaries/ForbiddenNames.cs."));
    }

    private static bool Exists(string name) => name is [.., '*']
        ? Real.Value.Any(real => real.StartsWith(name[..^1], StringComparison.Ordinal))
        : Real.Value.Contains(name);

    private static string[] ReadLibraries(string package)
    {
        using var file = JsonDocument.Parse(Repository.Read($"framework/{package}/packages.lock.json"));
        return
        [
            .. file.RootElement.GetProperty("dependencies").EnumerateObject().SelectMany(static target => target.Value.EnumerateObject())
                .Where(static library => library.Value.GetProperty("type").GetString() != "Project").Select(static library => library.Name),
        ];
    }
}
