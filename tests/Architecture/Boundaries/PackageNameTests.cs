using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class PackageNameTests
{
    [Fact]
    public void APackageHasTheNameOfItsFolder() => KnownViolations.Check("package-names",
        "the project file, the assembly and the NuGet package are named 'Larasharp.' plus the folder in framework/.",
        "rename them, or the folder.",
        from package in FrameworkPackage.All.Values
        let expected = $"Larasharp.{package.Name}"
        let project = Path.GetFileNameWithoutExtension(package.ProjectPath)
        from name in new[]
        {
            (Kind: "project file", Value: project),
            (Kind: "assembly", Value: package.Property("AssemblyName") ?? project),
            (Kind: "NuGet package", Value: package.Property("PackageId") ?? project),
        }
        where name.Value != expected
        select new Violation($"{package.Name} | {name.Kind} is {name.Value}", package.ProjectPath));
}
