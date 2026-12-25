using Larasharp.Framework.Tenancy.Processes;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control;

public sealed class ProcessRowTests
{
    private const string Current = "0f8f1c9e-3c55-4c0e-9d0b-3f3f0a3c7a01";
    private const string Other = "ffffffff-3c55-4c0e-9d0b-3f3f0a3c7a01";
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Theory]
    [InlineData(Current, false, 0, nameof(ProcessStanding.Confirmed))]
    [InlineData(Current, false, 900, nameof(ProcessStanding.Confirmed))]
    [InlineData(Current, true, 0, nameof(ProcessStanding.Waiting))]
    [InlineData(Other, false, 0, nameof(ProcessStanding.Waiting))]
    [InlineData(null, false, 29, nameof(ProcessStanding.Waiting))]
    [InlineData(Other, false, 30, nameof(ProcessStanding.Silent))]
    [InlineData(Current, true, 299, nameof(ProcessStanding.Silent))]
    [InlineData(Current, true, 300, nameof(ProcessStanding.Ended))]
    public void TheStandingFollowsTheRevisionTheWorkAndTheSilence(string? seen, bool isBusy, int silentSeconds, string expected) =>
        Assert.Equal(expected, Row(seen, isBusy ? [Tenant] : [Guid.CreateVersion7()], silentSeconds).StandingAt(new Guid(Current), Tenant).ToString());

    [Fact]
    public void WorkDoesNotMatterWithoutATenant() =>
        Assert.Equal(ProcessStanding.Confirmed, Row(Current, [Tenant], 0).StandingAt(new Guid(Current)));

    private static ProcessRow Row(string? seen, Guid[] busy, int silentSeconds) =>
        new(Guid.CreateVersion7(), "serve", "host", "1.0.0", seen is null ? null : new Guid(seen), busy, IsStopping: false, TimeSpan.FromSeconds(silentSeconds));
}
