using Larasharp.Framework.Tenancy.Central;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Central;

public sealed class CellTextTests
{
    [Theory]
    [InlineData("alter table public.\"Bücher 本\" owner to cell_a", "alter table public.\"Bücher 本\" owner to cell_a")]
    [InlineData("a\u001b[2Jb\r\nc\u0085d", "a[2Jbcd")]
    [InlineData("a\u202Eb\u2028c", "abc")]
    public void NothingFromACellControlsTheTerminal(string text, string expected) => Assert.Equal(expected, CellText.Clean(text));

    [Fact]
    public void ALongTextIsCut() => Assert.Equal("ab", CellText.Clean("a\nbc", limit: 2));
}
