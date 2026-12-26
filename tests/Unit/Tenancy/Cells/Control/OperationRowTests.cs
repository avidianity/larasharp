using Larasharp.Framework.Tenancy.Operations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control;

public sealed class OperationRowTests
{
    private static readonly Guid Id = Guid.CreateVersion7();

    /// <summary>After the point of no return an action names the retry as the only way, and then nothing may offer another one.</summary>
    [Theory]
    [InlineData(false, "A server does not answer.", true)]
    [InlineData(true, "A server does not answer.", true)]
    [InlineData(false, "The move only goes forward now, so continue with 'operation:retry {id}'.", false)]
    [InlineData(true, "There is no way back. Finish this operation with 'operation:retry {id}'.", false)]
    public void OnlyTheWaysThatExistAreOffered(bool isCancelled, string error, bool canCancel)
    {
        ArgumentNullException.ThrowIfNull(error);
        var row = new OperationRow(
            Id, "tenant.move", "{}", OperationRow.Broken, "open tenant", error.Replace("{id}", $"{Id}", StringComparison.Ordinal), HasStarted: true, isCancelled);

        foreach (var text in (string[])[row.Choices, row.BlockReason])
        {
            Assert.Contains($"'operation:retry {Id}'", text, StringComparison.Ordinal);
            Assert.Equal(canCancel, text.Contains($"'operation:cancel {Id}'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void TheInputIsShownWithoutTheTextThatOnlyTheToolNeeds()
    {
        const string Input = """{"tenant":"acme","description":"long","source_keys":{"APP_KEY":["abc"]}}""";
        var row = new OperationRow(Id, "tenant.move", Input, OperationRow.Broken, null, null, HasStarted: true, IsCancelled: false);

        Assert.Contains("(tenant.move tenant: \"acme\")", row.BlockReason, StringComparison.Ordinal);
    }
}
