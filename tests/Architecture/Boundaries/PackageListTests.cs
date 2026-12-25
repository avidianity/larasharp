using System.Text.RegularExpressions;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class PackageListTests
{
    private const string Aot = "tools/verify_aot.py";
    private static readonly string[] SearchingTools = ["tools/coverage.py", "tools/verify_packages.py"];

    [Fact]
    public void EveryListNamesEveryPackage() => KnownViolations.Check("package-lists",
        "each package is in the solution and in the tools that check all packages, and these lists name no package that does not exist.",
        "add the package to the list. In tools/verify_aot.py that is CORE_MODULES.",
        FindMissing().Concat(FindUnknown()).Concat(FindHandWritten()));

    /// <summary>A source generator runs in the compiler and never in an application, so the AOT check does not need it.</summary>
    private static IEnumerable<Violation> FindMissing()
    {
        var solution = Repository.Read("Larasharp.slnx");
        var modules = AotModules().Match(Repository.Read(Aot)).Groups["names"].Value;
        return FrameworkPackage.All.Values.SelectMany(package => new[]
        {
            (List: "Larasharp.slnx", IsListed: solution.Contains($"\"{package.ProjectPath}\"", StringComparison.Ordinal)),
            (List: Aot, IsListed: package.Property("BuildOutputTargetFolder")?.StartsWith("analyzers/", StringComparison.Ordinal) == true || modules.Contains($"\"{package.Name}\"", StringComparison.Ordinal)),
        }.Where(static entry => !entry.IsListed).Select(entry => new Violation($"{entry.List} | does not name {package.Name}", entry.List)));
    }

    /// <summary>A name of a package that is gone would stay in the ceilings for warnings without any effect.</summary>
    private static IEnumerable<Violation> FindUnknown()
    {
        var assemblies = FrameworkPackage.All.Values.Select(static package => Path.GetFileNameWithoutExtension(package.ProjectPath)).ToHashSet(StringComparer.Ordinal);
        return AssemblyNames().Matches(Repository.Read(Aot)).Select(static match => match.Groups["name"].Value)
            .Concat(ModuleNames().Matches(AotModules().Match(Repository.Read(Aot)).Groups["names"].Value).Select(static match => "Larasharp." + match.Groups["name"].Value))
            .Where(name => !assemblies.Contains(name)).Select(static name => new Violation($"{Aot} | names {name}, which does not exist", Aot));
    }

    /// <summary>These tools look into <c>framework/</c>, so they cannot forget a package while they do so.</summary>
    private static IEnumerable<Violation> FindHandWritten() => SearchingTools
        .Where(static tool => !Repository.Read(tool).Contains("(ROOT / \"framework\").glob(\"*/*.csproj\")", StringComparison.Ordinal))
        .Select(static tool => new Violation($"{tool} | does not search framework/ for the packages", tool));

    [GeneratedRegex(@"^CORE_MODULES = \((?<names>[^)]*)\)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex AotModules();

    [GeneratedRegex(@"""(?<name>[^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex ModuleNames();

    [GeneratedRegex(@"""(?<name>Larasharp\.[A-Z][A-Za-z0-9.]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex AssemblyNames();
}
