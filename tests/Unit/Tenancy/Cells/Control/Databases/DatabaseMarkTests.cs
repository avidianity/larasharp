using Larasharp.Framework.Tenancy.Databases;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class DatabaseMarkTests
{
    private const string Rights = "connect, create";
    private static readonly Guid Move = Guid.CreateVersion7();
    private static readonly Guid Other = Guid.CreateVersion7();

    [Theory]
    [InlineData("")]
    [InlineData("All of one tenant")]
    [InlineData("two\nlines\n")]
    [InlineData("larasharp is great\nlarasharp moves")]
    public void TheTextOfTheOperatorStays(string text)
    {
        foreach (var current in (string[])["", DatabaseMark.Fenced(Move), DatabaseMark.Copied(Move, Rights)])
        {
            foreach (var undone in (Guid[][])[[], [Move], [Other, Move]])
            {
                var read = DatabaseMark.Read(new DatabaseMark(text, undone, current).Write());
                Assert.Equal((text, current), (read.Text, read.Current));
                Assert.Equal(undone, read.Undone);
            }
        }
    }

    [Fact]
    public void EachMoveAndEachSideHasItsOwnLine() =>
        Assert.Equal(4, new HashSet<string>(StringComparer.Ordinal)
        {
            DatabaseMark.Fenced(Move), DatabaseMark.Copied(Move, Rights), DatabaseMark.Fenced(Other), DatabaseMark.Copied(Other, Rights),
        }.Count);

    /// <summary>A late step of any earlier move must find its note, also while another move uses the database.</summary>
    [Fact]
    public void NoNoteOfAnUndoneMoveIsLost()
    {
        var free = new DatabaseMark("text", [], "");
        Assert.Equal([Move, Other], free.End(Move).End(Other).End(Move).Undone);

        var fenced = free.End(Move) with { Current = DatabaseMark.Fenced(Other) };
        Assert.Equal(DatabaseMark.Fenced(Other), fenced.End(Move).Current);
        Assert.Equal("", fenced.End(Other).Current);
        Assert.Equal($"text\nlarasharp move {Move:D}: undone\nlarasharp move {Other:D}: undone", fenced.End(Other).Write());
    }

    [Theory]
    [InlineData(false, false, "connect")]
    [InlineData(true, false, "connect, create")]
    [InlineData(false, true, "connect, temporary")]
    [InlineData(true, true, "connect, create, temporary")]
    public void ACopyKeepsTheRightsForLater(bool canCreate, bool canUseTemporary, string rights)
    {
        Assert.Equal(rights, DatabaseMark.WriteRights(canCreate, canUseTemporary));
        var line = DatabaseMark.Copied(Move, rights);
        Assert.Equal(rights, DatabaseMark.FindRights(line));
        Assert.True(DatabaseMark.IsCopy(line, Move));
        Assert.False(DatabaseMark.IsCopy(line, Other));
        Assert.False(DatabaseMark.IsCopy(DatabaseMark.Fenced(Move), Move));
        Assert.Null(DatabaseMark.FindRights(DatabaseMark.Fenced(Move)));
        Assert.Null(DatabaseMark.FindRights(""));
    }
}
