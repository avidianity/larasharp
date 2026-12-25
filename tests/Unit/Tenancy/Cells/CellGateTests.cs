using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells;

/// <summary>The gate of a cell admits only what the process has read from the central database.</summary>
public sealed class CellGateTests
{
    private static readonly Tenant Moved = TenancyServices.NewTenant("aa");
    private static readonly Tenant Other = TenancyServices.NewTenant("bb");
    private readonly ManualTime time = new();
    private readonly CellGate gate;

    public CellGateTests() => gate = new CellGate(time);

    [Fact]
    public void NothingIsAdmittedBeforeTheTenantsAreRead()
    {
        Assert.StartsWith("The cell has not read its tenants yet.", Refusal(() => gate.Check(Other)), StringComparison.Ordinal);
        Assert.StartsWith("The cell has not read its tenants yet.", Refusal(() => gate.TryEnter(Other)), StringComparison.Ordinal);

        gate.Fail(new TenancyException("There is no cell 'x'."));
        Assert.Equal("There is no cell 'x'.", Refusal(() => gate.Check(Other)));
        gate.Prepare(Other);
        Assert.Equal("There is no cell 'x'.", Refusal(() => gate.TryEnter(Other)));

        gate.Replace(Serving(Other));
        Assert.Equal(TenantAccess.Open, gate.Check(Other));
        Assert.Equal(TenantAccess.Elsewhere, gate.Check(Moved));
    }

    /// <summary>The target of a move prepares the copy, while every other use of the tenant stays held.</summary>
    [Fact]
    public void PreparedTenantIsAdmittedOnlyWithItsNewDatabase()
    {
        gate.Replace(Serving());
        gate.Prepare(Moved with { DatabaseName = "copy" });

        Assert.Equal(TenantAccess.Open, gate.Check(Moved with { DatabaseName = "copy" }));
        Assert.NotEqual(TenantAccess.Open, gate.Check(Moved));

        gate.Replace(new Dictionary<Guid, TenantAssignment> { [Moved.Id] = new(Moved.DatabaseName, IsHeld: true) });
        Assert.Equal(TenantAccess.Open, gate.Check(Moved with { DatabaseName = "copy" }));
    }

    [Fact]
    public void ClosedGateReportsTheWorkThatStillRuns()
    {
        gate.Replace(Serving(Moved, Other));
        var work = gate.TryEnter(Moved);

        Assert.Equal([Moved.Id], gate.Close());
        Assert.Null(gate.TryEnter(Moved));
        Assert.Null(gate.TryEnter(Other));

        work!.Dispose();
        Assert.Empty(gate.Busy);
    }

    /// <summary>A process that the central database no longer hears must stop before another cell gets its tenants.</summary>
    [Fact]
    public void WorkIsRefusedWhenTheCentralDatabaseIsSilent()
    {
        gate.Replace(Serving(Moved));
        gate.Renew(time.GetTimestamp());
        var work = gate.TryEnter(Moved);
        time.Advance(CellGate.Lease - TimeSpan.FromTicks(1));
        Assert.Equal(TenantAccess.Open, gate.Check(Moved));

        time.Advance(TimeSpan.FromTicks(1));

        Assert.Equal(TenantAccess.Held, gate.Check(Moved));
        Assert.Equal(TenantAccess.Elsewhere, gate.Check(Other));
        Assert.Null(gate.TryEnter(Moved));
        Assert.Equal([Moved.Id], gate.Busy);
        gate.Renew(time.GetTimestamp());
        gate.TryEnter(Moved)!.Dispose();
        work!.Dispose();
    }

    /// <summary>A slow process looks at the time after it counted the work, so it never starts with an answer that is too old.</summary>
    [Fact]
    public void TimeIsCheckedAfterTheWorkIsCounted()
    {
        var watched = new WatchedTime();
        var slow = new CellGate(watched);
        slow.Replace(Serving(Moved));
        IReadOnlyCollection<Guid> counted = [];
        watched.OnRead = () => counted = slow.Busy;

        slow.TryEnter(Moved)!.Dispose();

        Assert.Equal([Moved.Id], counted);
    }

    private static string Refusal(Func<object?> use) => Assert.Throws<TenancyException>(() => _ = use()).Message;

    private static Dictionary<Guid, TenantAssignment> Serving(params Tenant[] tenants) =>
        tenants.ToDictionary(static tenant => tenant.Id, static tenant => new TenantAssignment(tenant.DatabaseName, IsHeld: false));
}
