using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Foundation.Exceptions;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Checks that ambient values other than the log context stay with the tenant that set them.</summary>
public sealed class TenantFlowTests : IAsyncDisposable
{
    private static readonly Tenant A = TenancyServices.NewTenant("aa");
    private static readonly Tenant B = TenancyServices.NewTenant("bb");
    private readonly ServiceProvider services = TenancyServices.Build();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ITenancy Tenancy => services.GetRequiredService<ITenancy>();

    [Fact]
    public Task ValidationServicesStayWithTheirTenant() => Tenancy.RunAsync(A, async outer =>
    {
        using var scope = ValidationSetup.UseServices(outer);
        await AssertVisibleOnlyToAAsync(static () => ValidationSetup.CurrentServices).ConfigureAwait(false);
    });

    [Fact]
    public Task AmbientTransactionStaysWithItsTenant() => Tenancy.RunAsync(A, async _ =>
    {
        using var scope = AmbientTransaction.Enter(new EmptyTransaction());
        await AssertVisibleOnlyToAAsync(static () => AmbientTransaction.Current).ConfigureAwait(false);
        using (AmbientTransaction.Suppress())
            Assert.Null(AmbientTransaction.Current);
        Assert.NotNull(AmbientTransaction.Current);
    });

    [Fact]
    public async Task CallbacksAreRefusedInAnotherTenantAndRunInTheFirst()
    {
        List<string?> ran = [];
        await Tenancy.RunAsync(A, _ => DatabaseTransaction.RunForTestAsync(Hooks(), async transaction =>
        {
            await Tenancy.RunAsync(B, _ => AssertRefusedAsync(transaction)).ConfigureAwait(false);
            await Tenancy.RunCentralAsync(_ => AssertRefusedAsync(transaction)).ConfigureAwait(false);
            await Tenancy.RunAsync(A, _ =>
            {
                transaction.AfterCommit(_ =>
                {
                    ran.Add(Tenancy.Current?.Code);
                    return Task.CompletedTask;
                });
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            Assert.Empty(ran);
        }, Token));
        Assert.Equal(["aa"], ran);
    }

    private static Task AssertRefusedAsync(DatabaseTransaction transaction)
    {
        Assert.Null(DatabaseTransaction.Current);
        Assert.Throws<IsolationScopeMismatchException>(() => transaction.AfterCommit(static _ => Task.CompletedTask));
        Assert.Throws<IsolationScopeMismatchException>(() => transaction.AfterRollback(static _ => Task.CompletedTask));
        return Task.CompletedTask;
    }

    private async Task AssertVisibleOnlyToAAsync(Func<object?> read)
    {
        var value = read();
        Assert.NotNull(value);
        await Tenancy.RunAsync(B, async _ =>
        {
            Assert.Null(read());
            await Tenancy.RunAsync(A, _ => AssertReadsAsync(value)).ConfigureAwait(false);
        }).ConfigureAwait(false);
        await Tenancy.RunCentralAsync(_ => AssertReadsAsync(null)).ConfigureAwait(false);
        await Tenancy.RunAsync(A, _ => AssertReadsAsync(value)).ConfigureAwait(false);
        Assert.Same(value, read());

        Task AssertReadsAsync(object? expected)
        {
            Assert.Same(expected, read());
            return Task.CompletedTask;
        }
    }

    private static DatabaseTransaction.Hooks Hooks() => new(
        static () => false,
        static _ => Task.CompletedTask,
        static _ => Task.CompletedTask,
        static () => Task.CompletedTask,
        static (_, _) => Task.CompletedTask,
        static (_, _) => Task.CompletedTask,
        static (_, _) => Task.CompletedTask);

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private sealed class EmptyTransaction : ITransactionContext
    {
        public object? Resource => null;

        public void AfterCommit(Func<CancellationToken, Task> callback) => throw new NotSupportedException();

        public void AfterRollback(Func<CancellationToken, Task> callback) => throw new NotSupportedException();
    }
}
