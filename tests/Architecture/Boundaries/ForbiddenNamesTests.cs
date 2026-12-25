using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class ForbiddenNamesTests
{
    [Fact]
    public void ARealNameOrItsStartPasses() => ForbiddenNames.AssertReal("Larasharp.Database", "Npgsql", "Azure.*");

    [Theory]
    [InlineData("Larasharp.NotAPackage")]
    [InlineData("Npgsqll")]
    [InlineData("Azurite.*")]
    public void ANameThatIsNoPackageFails(string name) =>
        Assert.Contains($"'{name}' is no framework assembly", Assert.ThrowsAny<Exception>(() => ForbiddenNames.AssertReal(name)).Message, StringComparison.Ordinal);
}
