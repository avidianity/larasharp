using Larasharp.Tests.PackageAuthor;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.PackageAuthor;

public sealed class ExternalPackageTests
{
    [Fact]
    public async Task ExternalDriversRunMigrationsAndDeliverAQueuedValue()
    {
        using var workspace = new TempWorkspace("external-package-");
        var result = await ExamplePackage.RunAsync(workspace.Root, TestContext.Current.CancellationToken);
        Assert.Equal((3, 0, "sent", "receipt"), result);
    }
}
