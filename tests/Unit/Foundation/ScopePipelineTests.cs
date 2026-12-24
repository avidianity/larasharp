using Larasharp.Framework.Foundation;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

public sealed class ScopePipelineTests
{
    [Fact]
    public void ApplicationWithoutScopesAcceptsEveryOrder()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        Assert.Same(app, app.NeedsIsolationScope("UseCookies"));
    }

    [Fact]
    public void MiddlewareThatComesAfterTheCheckIsRefusedAtOnce()
    {
        var pipeline = new ScopePipeline("UseTenancy", "tenant");
        using var services = new ServiceCollection().AddSingleton(pipeline).BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        pipeline.Open(app);
        pipeline.CloseMiddleware(app);
        pipeline.Verify();

        app.NeedsIsolationScope("UseCookies");
        var error = Assert.Throws<InvalidOperationException>(() => new ApplicationBuilder(services).NeedsIsolationScope("UseCookies"));
        Assert.StartsWith("'UseCookies' comes before 'UseTenancy'", error.Message, StringComparison.Ordinal);
    }
}
