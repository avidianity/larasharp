using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>A small server in the place of a cell, which shows what really arrives there.</summary>
internal sealed class TestCell : IAsyncDisposable
{
    private readonly WebApplication web;

    private TestCell(WebApplication web) => this.web = web;

    internal Uri Address => new(web.Urls.Single());

    internal static async Task<TestCell> StartAsync(RequestDelegate answer, MinDataRate? bodyRate = null)
    {
        var builder = WebApplication.CreateSlimBuilder(["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"]);
        builder.Services.Configure<KestrelServerOptions>(options =>
        {
            options.Limits.MaxRequestBodySize = null;
            options.Limits.MinRequestBodyDataRate = bodyRate;
        });
        var web = builder.Build();
        web.UseWebSockets();
        web.Run(answer);
        await web.StartAsync(TenancyWorkspace.Token).ConfigureAwait(false);
        return new TestCell(web);
    }

    public ValueTask DisposeAsync() => web.DisposeAsync();
}
