using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Checks that every way into a tenant passes the gate, and that a visit counts everything that it starts.</summary>
public sealed class TenantVisitTests : IAsyncDisposable
{
    private static readonly Tenant A = TenancyServices.NewTenant("aa");
    private static readonly Tenant B = TenancyServices.NewTenant("bb");
    private readonly AssignedTenantGate gate = new();
    private readonly ServiceProvider services;

    public TenantVisitTests()
    {
        services = TenancyServices.Build(configure: collection => collection.AddSingleton<ITenantGate>(gate));
        Open();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ITenancy Tenancy => services.GetRequiredService<ITenancy>();

    private ScopedWork Work => new(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<IIsolationScope>());

    [Fact]
    public async Task RefusedWorkDoesNotStart()
    {
        var ran = false;
        gate.Replace(Assign(A, isHeld: true));

        var held = await Assert.ThrowsAsync<TenantUnavailableException>(() => Tenancy.RunAsync(A, _ => Task.FromResult(ran = true)));
        var elsewhere = await Assert.ThrowsAsync<TenantUnavailableException>(() => Tenancy.RunAsync(B, _ => Task.FromResult(ran = true)));

        Assert.False(ran);
        Assert.Equal("Tenant 'aa' takes no work at the moment. Try again soon.", held.Message);
        Assert.Equal("Another installation works for tenant 'bb'.", elsewhere.Message);
        Assert.Null(Tenancy.Current);
        Assert.Empty(gate.Busy);
    }

    [Fact]
    public async Task HeldTenantFinishesWhatItStarted()
    {
        await Tenancy.RunAsync(A, async _ =>
        {
            Hold();
            Assert.Equal("aa", await Tenancy.RunAsync(A, _ => Task.FromResult(Tenancy.Current?.Code)).ConfigureAwait(true));
            await Tenancy.RunCentralAsync(async _ =>
            {
                Assert.Null(Tenancy.Current);
                Assert.Contains(A.Id, gate.Busy);
                Assert.Equal("aa", await Tenancy.RunAsync(A, _ => Task.FromResult(Tenancy.Current?.Code)).ConfigureAwait(true));
            }).ConfigureAwait(true);
            await Assert.ThrowsAsync<TenantUnavailableException>(() => Tenancy.RunAsync(B, _ => Task.CompletedTask)).ConfigureAwait(true);
        });
        Assert.Empty(gate.Busy);
        await Assert.ThrowsAsync<TenantUnavailableException>(() => Tenancy.RunAsync(A, _ => Task.CompletedTask));
    }

    [Fact]
    public Task ReturnFromAnotherTenantJoinsTheFirstVisit() => Tenancy.RunAsync(A, _ => Tenancy.RunAsync(B, async _ =>
    {
        Hold();
        Assert.Equal("aa", await Tenancy.RunAsync(A, _ => Task.FromResult(Tenancy.Current?.Code)).ConfigureAwait(true));
    }));

    [Fact]
    public async Task DetachedWorkBelongsToItsVisitAndIsCountedAfterItsCaller()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Exception> errors = [];
        List<string?> ran = [];
        Task detached = Task.CompletedTask;
        await Tenancy.RunAsync(A, _ =>
        {
            Hold();
            detached = Work.Start(async _ =>
            {
                await release.Task.ConfigureAwait(false);
                ran.Add(Tenancy.Current?.Code);
            }, errors.Add);
            return Task.CompletedTask;
        });

        Assert.Equal([A.Id], gate.Busy);
        release.SetResult();
        await detached.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal(["aa"], ran);
        Assert.Empty(errors);
        Assert.Empty(gate.Busy);
    }

    [Fact]
    public async Task CallbackAfterTheVisitNeedsTheGateAgain()
    {
        Func<Func<Task>, Task> enter = null!;
        await Tenancy.RunAsync(A, _ =>
        {
            enter = services.GetRequiredService<IIsolationScope>().Capture();
            return Task.CompletedTask;
        });
        var ran = 0;
        await enter(() => Task.FromResult(ran++));
        Hold();

        await Assert.ThrowsAsync<TenantUnavailableException>(() => enter(() => Task.FromResult(ran++)));

        Assert.Equal(1, ran);
    }

    [Fact]
    public async Task RefusalOfDetachedWorkGoesToItsErrorHandler()
    {
        var refused = new ScopedWork(services.GetRequiredService<IServiceScopeFactory>(), new ClosedScope());
        List<Exception> errors = [];

        await refused.Start(_ => Task.CompletedTask, errors.Add);

        Assert.IsType<TenantUnavailableException>(Assert.Single(errors));
    }

    [Fact]
    public async Task FailureOfTheErrorHandlerIsNotHandledAgain()
    {
        List<Exception> errors = [];
        var handlerFailure = new InvalidOperationException("handler");

        var detached = Work.Start(_ => throw new InvalidOperationException("work"), error =>
        {
            errors.Add(error);
            throw handlerFailure;
        });

        Assert.Same(handlerFailure, await Assert.ThrowsAsync<InvalidOperationException>(() => detached));
        Assert.Equal("work", Assert.Single(errors).Message);
    }

    /// <summary>The work fails, and then its isolation scope fails to close.</summary>
    [Fact]
    public async Task FailureToLeaveTheScopeAlsoGoesToTheErrorHandler()
    {
        var broken = new ScopedWork(services.GetRequiredService<IServiceScopeFactory>(), new BrokenScope());
        List<string> errors = [];

        await broken.Start(_ => throw new InvalidOperationException("work"), error => errors.Add(error.Message));

        Assert.Equal(["work", "leave"], errors);
    }

    /// <summary>A job that ran out of time still uses its services, after everything else of the visit ended.</summary>
    [Fact]
    public async Task ServiceScopeKeepsTheTenantCounted()
    {
        IServiceScope? scope = null;
        await Tenancy.RunAsync(A, provider =>
        {
            scope = provider.CreateScope();
            _ = scope.ServiceProvider.GetRequiredService<TenantScope>();
            return Task.CompletedTask;
        });

        Assert.Equal([A.Id], gate.Busy);
        scope!.Dispose();
        Assert.Empty(gate.Busy);
    }

    [Fact]
    public async Task PartsThatStartAndEndAtTheSameTimeAreAllCounted()
    {
        using var together = new Barrier(4);
        for (var round = 0; round < 50; round++)
        {
            var visit = new TenantVisit(A, gate.TryEnter(A)!, outer: null);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(
                () =>
                {
                    together.SignalAndWait(Token);
                    for (var part = 0; part < 500; part++)
                        visit.Hold()!.Dispose();
                },
                Token)));
            Assert.Equal([A.Id], gate.Busy);
            visit.Leave();
            Assert.Empty(gate.Busy);
            Assert.Null(visit.Hold());
        }
    }

    [Fact]
    public async Task FailedWorkLeavesTheCount()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Tenancy.RunAsync(A, static _ => throw new InvalidOperationException("broken")));
        Assert.Empty(gate.Busy);
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private static Dictionary<Guid, TenantAssignment> Assign(Tenant tenant, bool isHeld = false) =>
        new() { [tenant.Id] = new TenantAssignment(tenant.DatabaseName, isHeld) };

    private void Open() => gate.Replace(new Dictionary<Guid, TenantAssignment>
    {
        [A.Id] = new(A.DatabaseName, IsHeld: false),
        [B.Id] = new(B.DatabaseName, IsHeld: false),
    });

    private void Hold() => gate.Replace(new Dictionary<Guid, TenantAssignment>
    {
        [A.Id] = new(A.DatabaseName, IsHeld: true),
        [B.Id] = new(B.DatabaseName, IsHeld: true),
    });

    private sealed class ClosedScope : IIsolationScope
    {
        public string? Current => null;

        public Func<Func<Task>, Task> Capture() => static _ => throw new TenantUnavailableException("closed");
    }

    private sealed class BrokenScope : IIsolationScope
    {
        public string? Current => null;

        public Func<Func<Task>, Task> Capture() => static async work =>
        {
            await work().ConfigureAwait(false);
            throw new IOException("leave");
        };
    }
}
