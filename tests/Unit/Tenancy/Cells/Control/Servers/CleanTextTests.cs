using Larasharp.Framework.Tenancy.Servers;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Servers;

public sealed class CleanTextTests
{
    [Theory]
    [InlineData("alter table public.\"Bücher 本\" owner to cell_a", "alter table public.\"Bücher 本\" owner to cell_a")]
    [InlineData("a\u001b[2Jb\r\nc\u0085d", "a\uFFFD[2Jb\uFFFD\uFFFDc\uFFFDd")]
    [InlineData("a\u202Eb\u2028c", "a\uFFFDb\uFFFDc")]
    public void NothingFromACellControlsTheTerminal(string text, string expected) => Assert.Equal(expected, CleanText.From(text));
}
