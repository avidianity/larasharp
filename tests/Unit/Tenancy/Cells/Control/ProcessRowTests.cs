using Larasharp.Framework.Tenancy.Processes;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control;

public sealed class ProcessRowTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Theory]
    [InlineData(5L, false, 0, nameof(ProcessStanding.Confirmed))]
    [InlineData(6L, false, 0, nameof(ProcessStanding.Confirmed))]
    [InlineData(5L, false, 900, nameof(ProcessStanding.Confirmed))]
    [InlineData(5L, true, 0, nameof(ProcessStanding.Waiting))]
    [InlineData(4L, false, 0, nameof(ProcessStanding.Waiting))]
    [InlineData(null, false, 29, nameof(ProcessStanding.Waiting))]
    [InlineData(4L, false, 30, nameof(ProcessStanding.Silent))]
    [InlineData(5L, true, 299, nameof(ProcessStanding.Silent))]
    [InlineData(5L, true, 300, nameof(ProcessStanding.Ended))]
    public void TheStandingFollowsTheRevisionTheWorkAndTheSilence(long? seen, bool isBusy, int silentSeconds, string expected) =>
        Assert.Equal(expected, Row(seen, isBusy ? [Tenant] : [Guid.CreateVersion7()], silentSeconds).StandingAt(5, Tenant).ToString());

    [Fact]
    public void WorkDoesNotMatterWithoutATenant() =>
        Assert.Equal(ProcessStanding.Confirmed, Row(5, [Tenant], 0).StandingAt(5));

    private static ProcessRow Row(long? seen, Guid[] busy, int silentSeconds) =>
        new(Guid.CreateVersion7(), "serve", "host", "1.0.0", seen, busy, IsStopping: false, TimeSpan.FromSeconds(silentSeconds));
}
