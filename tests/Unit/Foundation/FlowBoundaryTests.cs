using Larasharp.Framework.Foundation.Isolation;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

public sealed class FlowBoundaryTests
{
    [Fact]
    public async Task NestedScopesRestoreAcrossAwaitAndRepeatedDisposal()
    {
        using var outer = IsolationFlow.Enter("A");
        using var inner = IsolationFlow.Enter("B");
        await Task.Yield();
        Assert.Equal("B", IsolationFlow.Current);
        inner.Dispose();
        inner.Dispose();
        Assert.Equal("A", IsolationFlow.Current);
        outer.Dispose();
        Assert.Null(IsolationFlow.Current);
    }

    [Fact]
    public void WrongOrderLeavesBothFramesIntact()
    {
        using var outer = IsolationFlow.Enter("A");
        using var inner = IsolationFlow.Enter("B");
        Assert.Throws<InvalidOperationException>(outer.Dispose);
        Assert.Equal("B", IsolationFlow.Current);
        inner.Dispose();
        Assert.Equal("A", IsolationFlow.Current);
        outer.Dispose();
        Assert.Null(IsolationFlow.Current);
    }

    [Fact]
    public async Task ChildDisposalCannotPreventParentRestoration()
    {
        using var scope = IsolationFlow.Enter("A");
        await Task.Run(() =>
        {
            scope.Dispose();
            Assert.Null(IsolationFlow.Current);
        }, TestContext.Current.CancellationToken);
        Assert.Equal("A", IsolationFlow.Current);
        scope.Dispose();
        Assert.Null(IsolationFlow.Current);
    }

    [Fact]
    public async Task ChildDisposalDoesNotHideAWrongOrderInTheParent()
    {
        using var outer = IsolationFlow.Enter("A");
        using var inner = IsolationFlow.Enter("B");
        await Task.Run(() =>
        {
            inner.Dispose();
            outer.Dispose();
            outer.Dispose();
        }, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(outer.Dispose);
        Assert.Equal("B", IsolationFlow.Current);
    }

    [Fact]
    public async Task OutstandingWorkRetainsItsOwnScope()
    {
        using var outer = IsolationFlow.Enter("A");
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string?> work;
        using (IsolationFlow.Enter("B"))
            work = ReadLaterAsync();
        Assert.Equal("A", IsolationFlow.Current);
        resume.SetResult();
        Assert.Equal("B", await work.ConfigureAwait(true));

        async Task<string?> ReadLaterAsync()
        {
            await resume.Task.ConfigureAwait(false);
            return IsolationFlow.Current;
        }
    }
}
