using Larasharp.Framework.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class MigrationCommandTests
{
    [Theory]
    [InlineData("unknown")]
    [InlineData("make:migration")]
    public Task RejectsUnknownOrIncompleteCommandsBeforeConnecting(string command) =>
        Assert.ThrowsAsync<ArgumentException>("args", () =>
            MigrationCommand.RunAsync([command], "", "testing", cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public Task RejectsExtraArgumentsBeforeConnecting() =>
        Assert.ThrowsAsync<ArgumentException>("args", () =>
            MigrationCommand.RunAsync(["migrate", "extra"], "", "testing", cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public Task RejectsPathSeparatorsInMigrationNames() =>
        Assert.ThrowsAsync<ArgumentException>("name", () =>
            MigrationCommand.RunAsync(["make:migration", "create_users/extra"], "", "local", cancellationToken: TestContext.Current.CancellationToken));
}
