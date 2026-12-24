using Larasharp.Framework.Context;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenancyManagerTests : IAsyncDisposable
{
    private static readonly Tenant A = NewTenant("aa");
    private static readonly Tenant B = NewTenant("bb");
    private readonly ServiceProvider services = Build();

    private ITenancy Tenancy => services.GetRequiredService<ITenancy>();

    private IIsolationScope Isolation => services.GetRequiredService<IIsolationScope>();

    private IContextRepository Log => services.GetRequiredService<IContextRepository>();

    [Fact]
    public async Task TenantIsCurrentOnlyInsideTheAction()
    {
        Assert.Null(Tenancy.Current);
        Assert.Null(Isolation.Current);
        Assert.Throws<NoCurrentTenantException>(() => Tenancy.Required);

        var result = await Tenancy.RunAsync(A, async _ =>
        {
            await Task.Yield();
            Assert.Same(A, Tenancy.Required);
            Assert.Equal(A.Id.ToString("D"), Isolation.Current);
            Assert.Equal("aa", Log.Get("tenant"));
            return 7;
        });

        Assert.Equal(7, result);
        Assert.Null(Tenancy.Current);
        Assert.False(Log.Has("tenant"));
    }

    [Fact]
    public async Task NestedRunsRestoreTheOuterTenant()
    {
        await Tenancy.RunAsync(A, async outer =>
        {
            await Tenancy.RunAsync(B, inner =>
            {
                Assert.Same(B, Tenancy.Current);
                Assert.NotSame(outer, inner);
                Assert.Equal("bb", Log.Get("tenant"));
                Assert.Same(B, inner.GetRequiredService<TenantScope>().Tenant);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            Assert.Same(A, Tenancy.Current);
            await Tenancy.RunCentralAsync(central =>
            {
                Assert.Null(Tenancy.Current);
                Assert.False(Log.Has("tenant"));
                Assert.Null(central.GetRequiredService<TenantScope>().Tenant);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            Assert.Same(A, Tenancy.Current);
            Assert.Equal("aa", Log.Get("tenant"));
            Assert.Same(A, outer.GetRequiredService<TenantScope>().Tenant);
        });
    }

    [Fact]
    public async Task FailureRestoresTheOuterTenant()
    {
        await Tenancy.RunAsync(A, async _ =>
        {
            await Assert.ThrowsAsync<TimeoutException>(() => Tenancy.RunAsync(B, static _ => throw new TimeoutException())).ConfigureAwait(false);
            await Assert.ThrowsAsync<TimeoutException>(() => Tenancy.RunCentralAsync<int>(static _ => throw new TimeoutException())).ConfigureAwait(false);
            Assert.Same(A, Tenancy.Current);
            Assert.Equal("aa", Log.Get("tenant"));
        });
        Assert.Null(Tenancy.Current);
    }

    [Fact]
    public async Task ParallelFlowsKeepTheirOwnTenant()
    {
        await Task.WhenAll(Enumerable.Range(0, 100).Select(index => Tenancy.RunAsync(index % 2 == 0 ? A : B, async scoped =>
        {
            var expected = index % 2 == 0 ? A : B;
            for (var round = 0; round < 20; round++)
            {
                await Task.Yield();
                Assert.Same(expected, Tenancy.Current);
            }

            await Parallel.ForAsync(0, 4, async (_, _) =>
            {
                await Task.Yield();
                Assert.Same(expected, Tenancy.Current);
            }).ConfigureAwait(false);
            Assert.Same(expected, await Task.Run(() => Tenancy.Current).ConfigureAwait(false));
            Assert.Same(expected, scoped.GetRequiredService<TenantScope>().Tenant);
        })));
        Assert.Null(Tenancy.Current);
    }

    [Fact]
    public async Task ServicesOfTheScopeAreBoundAndDisposed()
    {
        Probe? probe = null;
        await Tenancy.RunAsync(A, scoped =>
        {
            probe = scoped.GetRequiredService<Probe>();
            Assert.Same(scoped, Bound.Value);
            return Task.CompletedTask;
        });
        Assert.True(probe!.IsDisposed);
        Assert.Null(Bound.Value);
    }

    [Fact]
    public async Task MissingArgumentsAreRefused()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Tenancy.RunAsync(null!, static _ => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Tenancy.RunAsync(A, (Func<IServiceProvider, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Tenancy.RunCentralAsync((Func<IServiceProvider, Task<int>>)null!));
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private static readonly AsyncLocal<IServiceProvider?> Bound = new();

    private static ServiceProvider Build()
    {
        var collection = new ServiceCollection();
        new FoundationServiceProvider().Register(collection);
        new ContextServiceProvider().Register(collection);
        collection.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>(static async (provider, action) =>
        {
            Bound.Value = provider;
            await action().ConfigureAwait(false);
        });
        collection.AddScoped<Probe>();
        new TenancyServiceProvider().Register(collection);
        return collection.BuildServiceProvider(validateScopes: true);
    }

    private static Tenant NewTenant(string code) =>
        new(Guid.CreateVersion7(), code, code, "UTC", TenantStatus.Active, "tenant_" + code);

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "The container creates it.")]
    private sealed class Probe : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }
}
