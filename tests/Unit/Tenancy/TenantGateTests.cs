using Larasharp.Framework.Tenancy;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Checks which tenants the gate admits, and that no work starts unseen while the assignments change.</summary>
public sealed class TenantGateTests
{
    private static readonly Tenant A = TenancyServices.NewTenant("aa");
    private static readonly Tenant B = TenancyServices.NewTenant("bb");

    [Fact]
    public void GateAdmitsOnlyAssignedTenantsWithTheirCurrentDatabase()
    {
        var gate = new AssignedTenantGate();
        Assert.Equal(TenantAccess.Elsewhere, gate.Check(A));
        Assert.Null(gate.TryEnter(A));

        gate.Replace(Assign(A));
        Assert.Equal(TenantAccess.Open, gate.Check(A));
        Assert.Equal(TenantAccess.Elsewhere, gate.Check(B));
        var moved = A with { DatabaseName = "tenant_aa_2" };
        Assert.Equal(TenantAccess.Held, gate.Check(moved));
        Assert.Null(gate.TryEnter(moved));

        gate.Replace(Assign(A, isHeld: true));
        Assert.Equal(TenantAccess.Held, gate.Check(A));
        Assert.Null(gate.TryEnter(A));
    }

    [Fact]
    public void GateCountsWorkUntilItsLastEntryEnds()
    {
        var gate = new AssignedTenantGate();
        gate.Replace(Assign(A));
        var first = gate.TryEnter(A)!;
        var second = gate.TryEnter(A)!;

        Assert.Equal([A.Id], gate.Replace(Assign(A, isHeld: true)));
        first.Dispose();
        first.Dispose();
        Assert.Equal([A.Id], gate.Busy);
        second.Dispose();
        Assert.Empty(gate.Busy);
    }

    /// <summary>A switch that finds no running work must be sure that none starts any more.</summary>
    [Fact]
    public async Task NoWorkRunsAfterTheCountReachedZero()
    {
        var token = TestContext.Current.CancellationToken;
        var gate = new AssignedTenantGate();
        var switched = 0;
        var violations = 0;
        var entries = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var entry = gate.TryEnter(A);
                if (entry is null)
                    continue;
                Interlocked.Increment(ref entries);
                if (Volatile.Read(ref switched) == 1)
                    Interlocked.Increment(ref violations);
                Thread.SpinWait(20);
                if (Volatile.Read(ref switched) == 1)
                    Interlocked.Increment(ref violations);
            }
        }, token)).ToArray();

        // A busy machine can start the workers late, so the rounds go on until the workers took part.
        for (var round = 0; round < 3000 || Volatile.Read(ref entries) < 1000; round++)
        {
            token.ThrowIfCancellationRequested();
            gate.Replace(Assign(A));
            Thread.SpinWait(200);
            var busy = gate.Replace(Assign(A, isHeld: true));
            while (busy.Count > 0)
                busy = gate.Busy;
            Volatile.Write(ref switched, 1);
            Thread.SpinWait(200);
            Volatile.Write(ref switched, 0);
        }

        await stop.CancelAsync();
        await Task.WhenAll(workers);
        Assert.Equal(0, violations);
    }

    private static Dictionary<Guid, TenantAssignment> Assign(Tenant tenant, bool isHeld = false) =>
        new() { [tenant.Id] = new TenantAssignment(tenant.DatabaseName, isHeld) };
}
