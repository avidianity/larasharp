using Larasharp.Framework.Scheduling;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class CronExpressionTests
{
    [Fact]
    public void NextLeapDaySkipsNonLeapYears()
    {
        var leapDay = new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(leapDay.AddYears(4), CronExpression.Parse("0 0 29 2 *").Next(leapDay));
    }

    [Fact]
    public void ImpossibleDatesHaveNoNextOccurrence() =>
        Assert.Null(CronExpression.Parse("0 0 31 4 *").Next(DateTimeOffset.UnixEpoch));
}
